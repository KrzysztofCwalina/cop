// Checks expression types and declaration compatibility before execution.

namespace Cop.Lang.Interpreter;

using Cop.Lang.Ast;

/// <summary>
/// Static type-checking pass for <c>cop verify</c>. It infers the type of expressions where it
/// can do so with confidence and reports an error when a function-call argument's inferred type
/// is definitely incompatible with the callee's declared parameter type.
///
/// Design principle — <b>unknown means no error</b>. cop intentionally allows runtime-provided
/// names (dynamic provider fields, short predicate names, external exports), so the checker only
/// flags a problem when BOTH the argument's actual type and the parameter's expected type are
/// known and concrete and genuinely incompatible (accounting for subtyping and trait conformance).
/// Anything it cannot infer is treated as compatible, guaranteeing no false positives on the
/// existing corpus.
/// </summary>
public sealed partial class TypeChecker
{
    /// <summary>An inferred type: a type name, whether it is a collection, and whether the value
    /// may be missing (an optional `T?` field or parameter). Null = unknown.</summary>
    private sealed record IT(string Name, bool IsCollection, bool IsOptional = false);

    /// <summary>A callable signature (one overload).</summary>
    private sealed record Sig(string Name, IReadOnlyList<TypeRef?> Params, bool LastIsVariadic, TypeRef? Return, bool IsPredicate,
        FunctionDecl Declaration);

    // Merged type model (unioned across every declaration, local + imported).
    private readonly Dictionary<string, HashSet<string>> _bases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, TypeRef>> _props = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Sig>> _funcs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Sig>> _qualifiedFuncs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(TypeRef? Input, TypeRef Output)>> _narrowings = new(StringComparer.Ordinal); // predicate name -> narrowing overloads
    private readonly HashSet<string> _enums = new(StringComparer.Ordinal);
    private readonly HashSet<string> _knownTypes = new(StringComparer.Ordinal);

    // Builtin pseudo-predicates with special filter semantics that may shadow a same-named
    // declared function (e.g. `:empty` is collection-emptiness, not the files package's
    // `empty(Folder)`). Filter applications using these names are not type-checked. Derived from
    // the single IntrinsicRegistry so it can never drift from the language's actual built-ins.
    private static readonly HashSet<string> s_builtinFilterNames =
        IntrinsicRegistry.NameSet(o => o.IsBuiltinFilter);

    private readonly List<CopDiagnostic> _diagnostics = [];
    private string _file = "";
    private string? _src;

    // Per-declaration local variable types (parameters + let statements). null value = known-unknown.
    private readonly Dictionary<string, IT?> _locals = new(StringComparer.Ordinal);

    // Top-level `let` bindings visible across the whole program (one cop-checks/ folder).
    private readonly Dictionary<string, IT?> _topLevelLets = new(StringComparer.Ordinal);

    // Value paths (e.g. `item.File.Namespace`) proven present by an enclosing `!= nic` check.
    private readonly HashSet<string> _presentPaths = new(StringComparer.Ordinal);

    /// <summary>
    /// Type-checks <paramref name="filesToCheck"/>, using every module in
    /// <paramref name="allModules"/> (local + imported) to build the type/function model.
    /// </summary>
    public static IReadOnlyList<CopDiagnostic> Check(
        IEnumerable<ModuleNode> allModules,
        IEnumerable<(ModuleNode Module, string FilePath, string Source)> filesToCheck)
        => Check(allModules, filesToCheck, null);

    /// <summary>Checks modules using package-qualified callable signatures.</summary>
    public static IReadOnlyList<CopDiagnostic> Check(
        IEnumerable<ModuleNode> allModules,
        IEnumerable<(ModuleNode Module, string FilePath, string Source)> filesToCheck,
        IReadOnlyDictionary<string, List<ModuleNode>>? packageModules)
    {
        TypeChecker checker = new TypeChecker();
        List<(ModuleNode Module, string FilePath, string Source)> files = filesToCheck.ToList();
        if (packageModules is not null)
        {
            foreach ((string package, List<ModuleNode> modules) in packageModules)
            {
                foreach (FunctionDecl function in modules.SelectMany(m => m.Declarations)
                    .OfType<FunctionDecl>().Where(f => f.IsExported))
                {
                    string name = $"{package}.{function.Name}";
                    List<Sig> signatures = checker._qualifiedFuncs.TryGetValue(name, out List<Sig>? existing)
                        ? existing : (checker._qualifiedFuncs[name] = []);
                    signatures.Add(CreateSignature(function, name));
                }
            }
        }

        // Qualified signatures are indexed first so top-level lets like `csharp.parse()` get a type.
        checker.BuildModel(allModules, files.Select(f => f.Module));

        foreach ((ModuleNode? module, string? filePath, string? source) in files)
        {
            checker.CheckModule(module, filePath, source);
        }

        return checker._diagnostics;
    }

    /// <summary>
    /// Indexes every module and resolves top-level <c>let</c> types (two rounds, so a let may
    /// reference one declared later, e.g. checks referencing <c>codebase</c>). Shared by
    /// <see cref="Check"/> and the <see cref="SemanticModel"/> facade so <c>cop verify</c> and the
    /// editor use ONE type model and ONE inference engine.
    /// </summary>
    private void BuildModel(IEnumerable<ModuleNode> allModules, IEnumerable<ModuleNode> letScope)
    {
        foreach (ModuleNode module in allModules)
        {
            IndexModule(module);
        }

        List<ModuleNode> scope = letScope.ToList();
        for (int round = 0; round < 2; round++)
        {
            foreach (ModuleNode? module in scope)
            {
                foreach (Declaration decl in module.Declarations)
                {
                    if (decl is LetDecl ld)
                    {
                        _topLevelLets[ld.Name] =
                            ld.TypeAnnotation is not null ? ToIT(ld.TypeAnnotation) : InferExpr(ld.Value);
                    }
                }
            }
        }
    }

    // ── Model building ──────────────────────────────────────────────────────

    private void IndexModule(ModuleNode module)
    {
        foreach (Declaration decl in module.Declarations)
        {
            switch (decl)
            {
                case TypeDecl td:
                    _knownTypes.Add(td.Name);
                    HashSet<string> bases = _bases.TryGetValue(td.Name, out HashSet<string>? b) ? b : (_bases[td.Name] = new(StringComparer.Ordinal));
                    if (!string.IsNullOrEmpty(td.BaseType))
                    {
                        bases.Add(td.BaseType);
                    }

                    if (td.Traits is not null)
                    {
                        foreach (string t in td.Traits)
                        {
                            bases.Add(t);
                        }
                    }

                    Dictionary<string, TypeRef> props = _props.TryGetValue(td.Name, out Dictionary<string, TypeRef>? p) ? p : (_props[td.Name] = new(StringComparer.Ordinal));
                    foreach (PropertyDecl pd in td.Properties)
                    {
                        props[pd.Name] = pd.IsOptional ? pd.Type with { IsOptional = true } : pd.Type;
                    }

                    break;

                case EnumDecl ed:
                    _enums.Add(ed.Name);
                    _knownTypes.Add(ed.Name);
                    break;

                case FlagsDecl fd:
                    _enums.Add(fd.Name);
                    _knownTypes.Add(fd.Name);
                    break;

                case FunctionDecl fn:
                    List<Sig> sigs = _funcs.TryGetValue(fn.Name, out List<Sig>? s) ? s : (_funcs[fn.Name] = []);
                    sigs.Add(CreateSignature(fn, fn.Name));
                    // A narrowing predicate (`predicate p(T) : NarrowType => ...`) narrows the
                    // element type when used as a filter. A plain boolean predicate (ReturnType
                    // "bool" or none) does NOT narrow — it preserves the element type. Narrowing
                    // predicates are overloaded by input type (asCSharp(Type)/(Method)/(Statement)),
                    // so we record each (input, output) overload.
                    if (fn.IsPredicate && fn.ReturnType is not null
                        && !string.Equals(fn.ReturnType.Name, "bool", StringComparison.Ordinal)
                        && fn.Params.Count == 1)
                    {
                        List<(TypeRef? Input, TypeRef Output)> list = _narrowings.TryGetValue(fn.Name, out List<(TypeRef? Input, TypeRef Output)>? nl) ? nl : (_narrowings[fn.Name] = []);
                        list.Add((fn.Params[0].Type, fn.ReturnType));
                    }
                    break;
            }
        }
    }

    private static Sig CreateSignature(FunctionDecl function, string name)
    {
        List<TypeRef?> parameters = function.Params.Select(p => p.Type).ToList();
        bool variadic = parameters.Count > 0 && parameters[^1] is { IsCollection: true };
        return new Sig(name, parameters, variadic, function.ReturnType, function.IsPredicate, function);
    }

    // ── Checking ────────────────────────────────────────────────────────────

    private void CheckModule(ModuleNode module, string filePath, string source)
    {
        _file = filePath;
        _src = source;
        foreach (Declaration decl in module.Declarations)
        {
            CheckDeclaration(decl);
        }
    }

    private void CheckDeclaration(Declaration decl)
    {
        _locals.Clear();
        switch (decl)
        {
            case FunctionDecl fn:
                foreach (Parameter prm in fn.Params)
                {
                    _locals[prm.Name] = prm.Type is null ? null : ToIT(prm.Type);
                }

                if (fn.Guard is not null)
                {
                    WalkExpr(fn.Guard);
                    WithPresent(fn.Guard, true, () => CheckBody(fn.Body));
                }
                else
                {
                    CheckBody(fn.Body);
                }

                break;
            case LetDecl ld:
                WalkExpr(ld.Value);
                break;
            case CommandDecl cmd:
                foreach (Statement st in cmd.Body)
                {
                    CheckStatement(st);
                }

                break;
        }
    }

    private void CheckBody(FunctionBody body)
    {
        switch (body)
        {
            case ExpressionBody eb: WalkExpr(eb.Expr); break;
            case BlockBody bb: foreach (Statement st in bb.Statements) { CheckStatement(st); } break;
        }
    }

    private void CheckStatement(Statement st)
    {
        switch (st)
        {
            case LetStatement ls:
                WalkExpr(ls.Value);
                _locals[ls.Name] = ls.TypeAnnotation is not null ? ToIT(ls.TypeAnnotation) : InferExpr(ls.Value);
                break;
            case ExpressionStatement es: WalkExpr(es.Expr); break;
            case ForEachStatement fe:
                WalkExpr(fe.Collection);
                foreach (Statement s in fe.Body)
                {
                    CheckStatement(s);
                }

                break;
        }
    }

    /// <summary>Recursively walks an expression, type-checking every call/filter inside it.</summary>
    private void WalkExpr(Expression? expr)
    {
        switch (expr)
        {
            case null: return;
            case BinaryExpr { Op: BinaryOp.And } and:
                WalkExpr(and.Left);
                WithPresent(and.Left, true, () => WalkExpr(and.Right));
                break;
            case BinaryExpr { Op: BinaryOp.Or } or:
                WalkExpr(or.Left);
                WithPresent(or.Left, false, () => WalkExpr(or.Right));
                break;
            case BinaryExpr be: WalkExpr(be.Left); WalkExpr(be.Right); break;
            case UnaryExpr ue: WalkExpr(ue.Operand); break;
            case CallExpr ce:
                WalkExpr(ce.Callee);
                WithItemOf(ce.Callee, () =>
                {
                    foreach (Expression a in ce.Args)
                    {
                        WalkExpr(a);
                    }
                });

                CheckDirectCall(ce);
                break;
            case MemberExpr me: WalkExpr(me.Object); break;
            case IndexExpr ie: WalkExpr(ie.Object); WalkExpr(ie.Index); break;
            case ConditionalExpr c:
                WalkExpr(c.Condition);
                WithPresent(c.Condition, true, () => WalkExpr(c.Then));
                WithPresent(c.Condition, false, () => WalkExpr(c.Else));
                break;
            case MatchExpr m: WalkExpr(m.Discriminant); foreach (MatchArm arm in m.Arms) { WalkExpr(arm.Body); } break;
            case ListExpr l: foreach (Expression el in l.Elements) { WalkExpr(el); } break;
            case ObjectExpr o: foreach (FieldInit f in o.Fields) { WalkExpr(f.Value); } break;
            case InterpolatedStringExpr s:
                foreach (StringPart part in s.Parts)
                {
                    if (part is ExpressionPart ep)
                    {
                        WalkExpr(ep.Expr);
                    }
                }

                break;
            case FilterExpr fe:
                WalkExpr(fe.Collection);
                CheckFilter(fe);
                break;
            case ForEachExpr fee:
                WalkExpr(fee.Loop.Collection);
                foreach (Statement s in fee.Loop.Body)
                {
                    CheckStatement(s);
                }

                break;
        }
    }

    /// <summary>
    /// Runs <paramref name="walk"/> with every value path that <paramref name="condition"/> proves
    /// present (when it evaluates to <paramref name="whenTrue"/>) treated as non-missing.
    /// </summary>
    private void WithPresent(Expression condition, bool whenTrue, Action walk)
    {
        List<string> paths = [];
        CollectPresentPaths(condition, whenTrue, paths);
        List<string> added = paths.Where(_presentPaths.Add).ToList();
        try
        {
            walk();
        }
        finally
        {
            foreach (string path in added)
            {
                _presentPaths.Remove(path);
            }
        }
    }

    private static void CollectPresentPaths(Expression condition, bool whenTrue, List<string> paths)
    {
        switch (condition)
        {
            case BinaryExpr { Op: BinaryOp.And } both when whenTrue:
                CollectPresentPaths(both.Left, true, paths);
                CollectPresentPaths(both.Right, true, paths);
                break;
            case BinaryExpr { Op: BinaryOp.Or } either when !whenTrue:
                CollectPresentPaths(either.Left, false, paths);
                CollectPresentPaths(either.Right, false, paths);
                break;
            case BinaryExpr { Op: BinaryOp.NotEqual or BinaryOp.Equal } cmp
                when (cmp.Op == BinaryOp.NotEqual) == whenTrue:
                Expression? checkedValue = IsNic(cmp.Right) ? cmp.Left : IsNic(cmp.Left) ? cmp.Right : null;
                for (string? path = checkedValue is null ? null : PathOf(checkedValue);
                    path is not null;
                    path = path.LastIndexOf('.') is int dot and > 0 ? path[..dot] : null)
                {
                    paths.Add(path);
                }

                break;
            case UnaryExpr { Op: UnaryOp.Not } not:
                CollectPresentPaths(not.Operand, !whenTrue, paths);
                break;
        }
    }

    private static bool IsNic(Expression expression) => expression is LiteralExpr { Value: null };

    private static string? PathOf(Expression expression) => expression switch
    {
        IdentifierExpr id => id.Name,
        MemberExpr member when PathOf(member.Object) is string parent => $"{parent}.{member.Member}",
        _ => null
    };

    private IT? MarkPresent(Expression expression, IT? type) =>
        type is { IsOptional: true } && PathOf(expression) is string path && _presentPaths.Contains(path)
            ? type with { IsOptional = false }
            : type;

    /// <summary>
    /// Runs <paramref name="walk"/> with the implicit <c>item</c> bound to the element type when
    /// <paramref name="callee"/> is a method on a collection (e.g. <c>files.Where(...)</c>).
    /// </summary>
    private void WithItemOf(Expression callee, Action walk)
    {
        IT? collection = callee is MemberExpr method ? InferExpr(method.Object) : null;
        if (collection is not { IsCollection: true })
        {
            walk();
            return;
        }

        bool hadItem = _locals.TryGetValue("item", out IT? previous);
        _locals["item"] = ElementType(collection);
        try
        {
            walk();
        }
        finally
        {
            if (hadItem)
            {
                _locals["item"] = previous;
            }
            else
            {
                _locals.Remove("item");
            }
        }
    }

    /// <summary>Checks a direct call <c>f(args)</c> against the declared signature(s) of f.</summary>
    private void CheckDirectCall(CallExpr call)
    {
        string? name = call.Callee switch
        {
            IdentifierExpr id => id.Name,
            MemberExpr { Object: IdentifierExpr package } member
                when !_locals.ContainsKey(package.Name) && !_topLevelLets.ContainsKey(package.Name)
                => $"{package.Name}.{member.Member}",
            _ => null
        };
        if (name is null)
        {
            return;
        }

        Dictionary<string, List<Sig>> functions = call.Callee is IdentifierExpr ? _funcs : _qualifiedFuncs;
        if (!functions.TryGetValue(name, out List<Sig>? overloads))
        {
            return;
        }

        List<IT?> argTypes = call.Args.Select(InferExpr).ToList();
        CheckAgainstOverloads(name, overloads, argTypes, call.Line);
    }

    /// <summary>
    /// Checks a colon filter/application <c>collection:pred</c> or <c>collection:method(args)</c>.
    /// The collection's element type becomes the implicit first argument.
    /// </summary>
    private void CheckFilter(FilterExpr filter)
    {
        IT? elem = ElementType(InferExpr(filter.Collection));

        switch (filter.Predicate)
        {
            case IdentifierExpr pid:
                // collection:predicate  → predicate(element). Skip builtin pseudo-predicates
                // (e.g. `:empty`) whose runtime semantics differ from any same-named declared
                // function.
                if (!s_builtinFilterNames.Contains(pid.Name) && _funcs.TryGetValue(pid.Name, out List<Sig>? preds))
                {
                    CheckAgainstOverloads(pid.Name, preds, [elem], filter.Line);
                }

                break;
            case CallExpr pcall when pcall.Callee is IdentifierExpr mid:
                // collection:method(args) → method(element, args...)
                foreach (Expression a in pcall.Args)
                {
                    WalkExpr(a);
                }

                if (!s_builtinFilterNames.Contains(mid.Name) && _funcs.TryGetValue(mid.Name, out List<Sig>? methods))
                {
                    List<IT?> args = new List<IT?> { elem };
                    args.AddRange(pcall.Args.Select(InferExpr));
                    CheckAgainstOverloads(mid.Name, methods, args, filter.Line);
                }
                break;
        }
    }

    /// <summary>
    /// Reports an error only when NO declared overload can accept the given argument types AND at
    /// least one argument is a confident, concrete mismatch (so partial/unknown info never errors).
    /// </summary>
    private void CheckAgainstOverloads(string name, List<Sig> overloads, List<IT?> args, int line)
    {
        List<Sig> matchingArity = overloads.Where(sig =>
            args.Count >= sig.Params.Count - (sig.LastIsVariadic ? 1 : 0)
            && (sig.LastIsVariadic || args.Count <= sig.Params.Count)).ToList();
        if (matchingArity.Count > 0)
        {
            overloads = matchingArity;
        }

        // If any overload plausibly accepts the args, accept (overload resolution is permissive).
        foreach (Sig sig in overloads)
        {
            if (Accepts(sig, args, out _))
            {
                return;
            }
        }

        // No overload accepts. Find the most specific concrete mismatch to report (single-overload
        // case gives the clearest message; with multiple overloads we only report if every overload
        // fails for the SAME definite reason on the same argument).
        List<string?> mismatches = [];
        foreach (Sig overload in overloads)
        {
            Accepts(overload, args, out string? mismatch);
            mismatches.Add(mismatch);
        }
        if (mismatches.Count > 0 && mismatches[0] is { } first
            && mismatches.All(m => m == first))
        {
            Report(first, line);
        }
    }

    /// <summary>
    /// True if <paramref name="sig"/> can accept <paramref name="args"/>. When it cannot AND the
    /// reason is a confident concrete type mismatch, <paramref name="mismatch"/> describes it;
    /// when the failure is only due to unknown/uninferred info, returns true (no error).
    /// </summary>
    private bool Accepts(Sig sig, List<IT?> args, out string? mismatch)
    {
        mismatch = null;
        int fixedCount = sig.LastIsVariadic ? sig.Params.Count - 1 : sig.Params.Count;

        // Arity: too few fixed args, or too many when not variadic — but only treat as a hard
        // mismatch when we are confident (variadic/param-array semantics make this fuzzy, so we
        // do NOT flag arity here to stay conservative; argument-type checking is the focus).
        if (!sig.LastIsVariadic && args.Count > sig.Params.Count)
        {
            return true;  // skip (lenient)
        }

        if (args.Count < fixedCount)
        {
            return true;                                // skip (lenient)
        }

        for (int i = 0; i < args.Count; i++)
        {
            TypeRef? expected = i < sig.Params.Count ? sig.Params[i]
                         : (sig.LastIsVariadic ? sig.Params[^1] : null);
            IT? actual = args[i];
            if (!Assignable(actual, expected, out string? why))
            {
                mismatch = $"'{sig.Name}' argument {i + 1} expects {Describe(expected)}, got {Describe(actual)}{why}";
                return false;
            }
        }
        return true;
    }

    // ── Compatibility ───────────────────────────────────────────────────────

    /// <summary>
    /// Returns true if a value of inferred type <paramref name="actual"/> is assignable to a
    /// parameter declared as <paramref name="expected"/>. Conservative: any uncertainty ⇒ true.
    /// </summary>
    private bool Assignable(IT? actual, TypeRef? expected, out string why)
    {
        why = "";
        if (expected is null)
        {
            return true;                      // untyped parameter
        }

        if (actual is null)
        {
            return true;                        // unknown argument type
        }

        string exp = expected.Name;
        if (GenericInference.IsTypeVariable(exp))
        {
            return true;  // generic parameter
        }

        string expl = exp.ToLowerInvariant();
        if (expl is "object" or "any")
        {
            return true;             // top type
        }

        if (exp.Contains("=>") || expl is "lambda" or "function" or "predicate" or "collection" or "provider")
        {
            return true;                                        // callable / opaque
        }

        // A value that may be missing (an optional `T?` field) fails at runtime when passed to a
        // parameter that does not accept a missing value.
        if (actual.IsOptional && !expected.IsOptional)
        {
            string parameterType = expected.IsCollection ? $"[{exp}]" : exp;
            why = $" (the value may be missing; declare the parameter as '{parameterType}?' or check it with '!= nic' first)";
            return false;
        }

        // Collection expectations: a collection arg is fine; a scalar arg we skip (cop may wrap).
        if (expected.IsCollection)
        {
            return true;
        }

        // Scalar expected, collection actual: the runtime cannot anchor/coerce a collection into a
        // single value — this is a real error (e.g. a toError anchor that is a collection).
        if (actual.IsCollection)
        {
            why = " (a collection, not a single value)";
            return false;
        }

        string act = actual.Name;
        if (string.Equals(act, exp, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        bool expIsPrimitive = IsPrimitive(expl);
        bool actIsPrimitive = IsPrimitive(act.ToLowerInvariant());

        // Enum members are strings at runtime; treat enum and string as mutually compatible.
        if ((_enums.Contains(exp) || expl == "string") && (_enums.Contains(act) || act.Equals("string", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (expIsPrimitive)
        {
            if (!actIsPrimitive)
            {
                return true;                   // named/unknown actual vs primitive — be lenient
            }
            // both primitive and not equal: int↔float widening is allowed; everything else mismatches.
            if (expl == "float" && (act.Equals("int", StringComparison.OrdinalIgnoreCase) || act.Equals("float", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            why = "";
            return false;
        }

        // Expected a named (record/trait) type.
        if (actIsPrimitive)
        {
            // A primitive where a named record type is expected is a real mismatch
            // (e.g. toError(123, ...) where a TextFilePosition is required).
            return false;
        }

        // Both named: assignable if actual is the same type, a subtype, or conforms to the trait.
        if (IsSubtypeOrConforms(act, exp))
        {
            return true;
        }

        // If we don't actually know the actual type (not in our model), stay lenient.
        if (!_knownTypes.Contains(act))
        {
            return true;
        }

        return false;
    }

    private bool IsSubtypeOrConforms(string actual, string expected)
    {
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        Stack<string> stack = new Stack<string>();
        stack.Push(actual);
        while (stack.Count > 0)
        {
            string t = stack.Pop();
            if (!seen.Add(t))
            {
                continue;
            }

            if (string.Equals(t, expected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (_bases.TryGetValue(t, out HashSet<string>? bases))
            {
                foreach (string b in bases)
                {
                    stack.Push(b);
                }
            }
        }
        return false;
    }

    private static bool IsPrimitive(string lower) =>
        lower is "string" or "int" or "float" or "bool" or "byte" or "bytes";

    // ── Inference ───────────────────────────────────────────────────────────

    /// <summary>Infers the type of an expression, or null when it cannot be determined confidently.</summary>
    private IT? InferExpr(Expression? expr)
    {
        if (_staticInference)
        {
            return InferStaticExpression(expr);
        }

        switch (expr)
        {
            case LiteralExpr lit:
                return lit.Value switch
                {
                    int => new IT("int", false),
                    long => new IT("int", false),
                    double => new IT("float", false),
                    float => new IT("float", false),
                    bool => new IT("bool", false),
                    string => new IT("string", false),
                    _ => null
                };

            case InterpolatedStringExpr: return new IT("string", false);

            case ListExpr list:
                if (list.Elements.Count == 0)
                {
                    return new IT("object", true);
                }

                IT? first = InferExpr(list.Elements[0]);
                return first is null ? new IT("object", true) : new IT(first.Name, true);

            case IdentifierExpr id:
                if (_locals.TryGetValue(id.Name, out IT? lt))
                {
                    return MarkPresent(id, lt);
                }

                if (_topLevelLets.TryGetValue(id.Name, out IT? tl))
                {
                    return tl;
                }

                return null;

            case MemberExpr me:
                return InferMember(me);

            case CallExpr ce:
                return InferCall(ce);

            case FilterExpr fe:
                return InferFilter(fe);

            case BinaryExpr be:
                if (IsBooleanOp(be.Op))
                {
                    return new IT("bool", false);
                }
                // `+` concatenates lists or adds scalars. For violation checks the common shape is
                // `let all = a + b + c` where each part is `[Violation]`; the result is that same
                // collection type. Inferring it (instead of giving up) is what lets the editor show
                // `[Violation]` on hover instead of "unknown", and is consistent for `cop verify`.
                return be.Op == BinaryOp.Add ? InferAddition(be.Left, be.Right) : null;

            case UnaryExpr ue:
                return ue.Op == UnaryOp.Not ? new IT("bool", false) : null;

            case ObjectExpr oe:
                return oe.TypeHint is not null ? new IT(oe.TypeHint, false) : new IT("object", false);

            case ConditionalExpr c:
                IT? t = InferExpr(c.Then);
                IT? e = InferExpr(c.Else);
                return t is not null && e is not null && t.Name == e.Name && t.IsCollection == e.IsCollection
                    ? t with { IsOptional = t.IsOptional || e.IsOptional }
                    : null;

            default: return null;
        }
    }

    /// <summary>
    /// Infers the type of <c>left + right</c>. <c>+</c> concatenates collections (e.g. unioning
    /// violation lists) or adds scalars. When both sides agree, that type is the result; when only
    /// one side is a known collection, the result is that collection (concatenation preserves it).
    /// </summary>
    private IT? InferAddition(Expression left, Expression right)
    {
        IT? l = InferExpr(left);
        IT? r = InferExpr(right);
        if (l is not null && r is not null)
        {
            // `name + 'Async'` yields a value even when one side may be missing.
            if (l.IsCollection == r.IsCollection && string.Equals(l.Name, r.Name, StringComparison.Ordinal))
            {
                return l with { IsOptional = l.IsOptional && r.IsOptional };
            }
        }
        if (l is { IsCollection: true })
        {
            return l;
        }

        if (r is { IsCollection: true })
        {
            return r;
        }

        return null;
    }

    private IT? InferMember(MemberExpr me)
    {
        IT? obj = InferExpr(me.Object);
        if (obj is null)
        {
            return null;
        }

        if (obj.IsCollection)
        {
            if (me.Member is "Count")
            {
                return new IT("int", false);
            }

            TypeRef? projected = LookupProperty(obj.Name, me.Member);
            return projected is null ? null : new IT(projected.Name, true);
        }
        TypeRef? pt = LookupProperty(obj.Name, me.Member);
        return pt is null ? null : MarkPresent(me, ToIT(pt) with { IsOptional = pt.IsOptional || obj.IsOptional });
    }

    private TypeRef? LookupProperty(string typeName, string member) => FindDeclaredProperty(typeName, member)?.Type;

    private (TypeRef Type, string DeclaringType)? FindDeclaredProperty(string typeName, string member)
    {
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
        Stack<string> stack = new Stack<string>();
        stack.Push(typeName);
        while (stack.Count > 0)
        {
            string t = stack.Pop();
            if (!seen.Add(t))
            {
                continue;
            }

            if (_props.TryGetValue(t, out Dictionary<string, TypeRef>? props) && props.TryGetValue(member, out TypeRef? pt))
            {
                return (pt, t);
            }

            if (_bases.TryGetValue(t, out HashSet<string>? bases))
            {
                foreach (string b in bases)
                {
                    stack.Push(b);
                }
            }
        }
        return null;
    }

    private IT? InferCall(CallExpr call)
    {
        if (call.Callee is MemberExpr
            { Member: "Where" or "where" or "WhereIn" or "whereIn" or "WhereNotIn" or "whereNotIn" } where
            && InferExpr(where.Object) is { IsCollection: true } collection)
        {
            return collection;
        }

        if (call.Callee is MemberExpr { Object: IdentifierExpr pkg } qualified
            && !_locals.ContainsKey(pkg.Name) && !_topLevelLets.ContainsKey(pkg.Name)
            && _qualifiedFuncs.TryGetValue($"{pkg.Name}.{qualified.Member}", out List<Sig>? qs)
            && CommonReturnType(qs) is { } qrt && !GenericInference.IsTypeVariable(qrt.Name))
        {
            return ToIT(qrt);
        }

        if (call.Callee is not IdentifierExpr id)
        {
            return null;
        }

        TypeRef? rt = GetReturnType(id.Name);
        return rt is null || GenericInference.IsTypeVariable(rt.Name) ? null : ToIT(rt);
    }

    /// <summary>Return type of a function when it has exactly one (unambiguous) overload.</summary>
    private TypeRef? GetReturnType(string name) =>
        _funcs.TryGetValue(name, out List<Sig>? s) && s.Count == 1 ? s[0].Return : null;

    /// <summary>The return type shared by every overload (e.g. <c>parse()</c> and <c>parse(path)</c>), or null.</summary>
    private static TypeRef? CommonReturnType(List<Sig> overloads)
    {
        TypeRef? first = overloads.Count > 0 ? overloads[0].Return : null;
        return first is not null && overloads.All(o => o.Return is { } r
            && string.Equals(r.Name, first.Name, StringComparison.Ordinal)
            && r.IsCollection == first.IsCollection && r.IsOptional == first.IsOptional) ? first : null;
    }

    private IT? InferFilter(FilterExpr filter)
    {
        IT? coll = InferExpr(filter.Collection);
        IT? elem = ElementType(coll);

        switch (filter.Predicate)
        {
            case IdentifierExpr pid:
                // Narrowing predicate narrows the element.
                if (_narrowings.TryGetValue(pid.Name, out List<(TypeRef? Input, TypeRef Output)>? narrowOverloads))
                {
                    TypeRef? output = ResolveNarrowing(narrowOverloads, elem);
                    if (output is not null)
                    {
                        return new IT(output.Name, true);
                    }
                }
                // A declared boolean predicate is a filter — it preserves the element type.
                if (_funcs.ContainsKey(pid.Name))
                {
                    return coll is { IsCollection: true } ? coll : (elem is null ? null : new IT(elem.Name, true));
                }
                // A property name is a projection: collection:Prop maps each element to its Prop.
                if (elem is not null)
                {
                    TypeRef? proj = LookupProperty(elem.Name, pid.Name);
                    if (proj is not null)
                    {
                        return new IT(proj.Name, true);
                    }
                }
                return null; // unknown predicate/projection — element type is undetermined
            case CallExpr pcall when pcall.Callee is IdentifierExpr mid:
                // collection:method(...) maps each element to method's return type.
                TypeRef? rt = GetReturnType(mid.Name);
                return rt is null ? null : new IT(rt.Name, true);
            default:
                return coll;
        }
    }

    /// <summary>Picks the narrowing overload whose declared input matches the element type.</summary>
    private TypeRef? ResolveNarrowing(List<(TypeRef? Input, TypeRef Output)> overloads, IT? elem)
    {
        if (elem is null)
        {
            return overloads.Count == 1 ? overloads[0].Output : null; // ambiguous when unknown
        }

        foreach ((TypeRef? input, TypeRef? output) in overloads)
        {
            if (input is null)
            {
                return output;
            }

            if (string.Equals(input.Name, elem.Name, StringComparison.OrdinalIgnoreCase)
                || IsSubtypeOrConforms(elem.Name, input.Name))
            {
                return output;
            }
        }
        return null; // no matching overload — preserve the element type
    }

    private static IT? ElementType(IT? collection) =>
        collection is null ? null : new IT(collection.Name, false);

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static IT ToIT(TypeRef t) => new(t.Name, t.IsCollection, t.IsOptional);

    private static bool IsBooleanOp(BinaryOp op) => op is
        BinaryOp.Equal or BinaryOp.NotEqual or BinaryOp.LessThan or BinaryOp.LessOrEqual or
        BinaryOp.GreaterThan or BinaryOp.GreaterOrEqual or BinaryOp.And or BinaryOp.Or;

    private string Describe(IT? t) =>
        t is null ? "an unknown value" : (t.IsCollection ? $"a collection of {t.Name}" : t.Name) + (t.IsOptional ? "?" : "");

    private string Describe(TypeRef? t) =>
        t is null ? "any" : (t.IsCollection ? $"a collection of {t.Name}" : t.Name) + (t.IsOptional ? "?" : "");

    private void Report(string message, int line)
    {
        string? sourceLine = _src is not null ? ParseException.GetSourceLine(_src, line) : null;
        _diagnostics.Add(new CopDiagnostic(CopDiagnosticSeverity.Error, message, _file, line, SourceLine: sourceLine));
    }

    // ── SemanticModel facade hooks ───────────────────────────────────────────
    // Editor hover/completion run the REAL type model + inference (the same code that powers
    // `cop verify`), exposed here so tooling never reimplements the compiler.

    /// <summary>Builds a checker populated with the merged type model, for editor queries.</summary>
    internal static TypeChecker ForModel(IEnumerable<ModuleNode> modules) => ForModel(modules, staticInference: false);

    private static TypeChecker ForModel(IEnumerable<ModuleNode> modules, bool staticInference)
    {
        TypeChecker checker = new TypeChecker { _staticInference = staticInference };
        List<ModuleNode> mods = modules.ToList();
        checker.BuildModel(mods, mods);
        return checker;
    }

    /// <summary>Infers the type of an expression with an explicit local scope (e.g. the implicit
    /// <c>item</c> or a predicate parameter), using the real inference engine.</summary>
    internal TypeInfo? InferWithLocals(Expression? expr, IReadOnlyDictionary<string, TypeInfo>? locals)
    {
        _locals.Clear();
        if (locals is not null)
        {
            foreach (KeyValuePair<string, TypeInfo> kv in locals)
            {
                _locals[kv.Key] = new IT(kv.Value.Name, kv.Value.IsCollection);
            }
        }

        IT? it = InferExpr(expr);
        return it is null ? null : new TypeInfo(it.Name, it.IsCollection);
    }

    /// <summary>Finds a property by name, walking base types/traits; returns its declaring type.</summary>
    internal PropertyInfo? FindProperty(string typeName, string member)
        => FindDeclaredProperty(typeName, member) is { } found
            ? new PropertyInfo(member, found.Type.IsCollection ? $"[{found.Type.Name}]" : found.Type.Name, found.DeclaringType)
            : null;

    /// <summary>Enumerates all properties of a type, including inherited ones (deduped by name).</summary>
    internal IReadOnlyList<PropertyInfo> AllProperties(string typeName)
    {
        List<PropertyInfo> result = new List<PropertyInfo>();
        HashSet<string> seenProp = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> seenType = new HashSet<string>(StringComparer.Ordinal);
        Stack<string> stack = new Stack<string>();
        stack.Push(typeName);
        while (stack.Count > 0)
        {
            string t = stack.Pop();
            if (!seenType.Add(t))
            {
                continue;
            }

            if (_props.TryGetValue(t, out Dictionary<string, TypeRef>? props))
            {
                foreach (KeyValuePair<string, TypeRef> kv in props)
                {
                    if (seenProp.Add(kv.Key))
                    {
                        result.Add(new PropertyInfo(kv.Key, kv.Value.IsCollection ? $"[{kv.Value.Name}]" : kv.Value.Name, t));
                    }
                }
            }

            if (_bases.TryGetValue(t, out HashSet<string>? bases))
            {
                foreach (string b in bases)
                {
                    stack.Push(b);
                }
            }
        }
        return result;
    }

    /// <summary>Signature info for a declared predicate or function (first overload).</summary>
    internal CallableInfo? Callable(string name)
    {
        if (!_funcs.TryGetValue(name, out List<Sig>? sigs) || sigs.Count == 0)
        {
            return null;
        }

        return ToCallableInfo(name, sigs[0]);
    }

    /// <summary>Signature info for EVERY overload of a declared predicate or function.</summary>
    internal IReadOnlyList<CallableInfo> AllCallables(string name)
    {
        if (!_funcs.TryGetValue(name, out List<Sig>? sigs))
        {
            return [];
        }

        return sigs.Select(sig => ToCallableInfo(name, sig)).ToList();
    }

    private CallableInfo ToCallableInfo(string name, Sig sig)
    {
        List<string?> pars = sig.Params.Select(p => p is null ? null : (p.IsCollection ? $"[{p.Name}]" : p.Name)).ToList();
        string? ret = sig.Return is null ? null : (sig.Return.IsCollection ? $"[{sig.Return.Name}]" : sig.Return.Name);
        return new CallableInfo(name, sig.IsPredicate, pars, ret, _narrowings.ContainsKey(name));
    }

    internal TypeInfo? TopLevelLet(string name, out bool found)
    {
        if (_topLevelLets.TryGetValue(name, out IT? it))
        {
            found = true;
            return it is null ? null : new TypeInfo(it.Name, it.IsCollection);
        }
        found = false;
        return null;
    }

    internal IReadOnlyCollection<string> LetNames() => _topLevelLets.Keys;
    internal IReadOnlyCollection<string> KnownTypes() => _knownTypes;
    internal IReadOnlyCollection<string> CallableNames() => _funcs.Keys;
    internal bool IsEnumName(string name) => _enums.Contains(name);
    internal bool IsKnownType(string name) => _knownTypes.Contains(name);
    internal bool IsSubtypeOf(string sub, string super) => IsSubtypeOrConforms(sub, super);
}
