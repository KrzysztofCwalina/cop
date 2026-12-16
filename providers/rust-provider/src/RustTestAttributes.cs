// Recognizes Rust attributes that mark test-only code.

namespace Cop.Providers.SourceParsers;

internal static class RustTestAttributes
{
    internal static bool IsTestOnly(IEnumerable<string> attributes, bool includeTest = false) =>
        attributes.Select(attribute => string.Concat(attribute.Where(c => !char.IsWhiteSpace(c))).Trim('#', '!', '[', ']'))
            .Any(attribute => attribute == "cfg(test)" || includeTest && attribute == "test");
}
