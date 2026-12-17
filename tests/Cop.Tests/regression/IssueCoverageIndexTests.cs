using NUnit.Framework;

namespace Cop.Tests;

[TestFixture]
public class IssueRegressionCoverageIndexTests
{
    private enum CoverageKind
    {
        ImplementedHere,
        CoveredBy,
        OutOfScope,
    }

    private sealed record IssueCoverage(int Issue, CoverageKind Kind, string Detail);

    private static readonly IssueCoverage[] Coverage =
    [
        new(1, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(2, CoverageKind.OutOfScope, "install/platform self-update failure not runnable on win-x64 CI"),
        new(3, CoverageKind.CoveredBy, "CodebaseModelPopulationTests"),
        new(4, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(5, CoverageKind.ImplementedHere, "IssueRegressionTests.Issue005_SingleFileRunIsIsolatedButFolderVerifyRejectsDuplicateMain"),
        new(6, CoverageKind.CoveredBy, "DeterminismAndScaleTests"),
        new(7, CoverageKind.OutOfScope, "installer/self-update target location not runnable on win-x64 CI"),
        new(8, CoverageKind.ImplementedHere, "IssueRegressionTests.Issue008_ProviderProgramInChecksFolderScansTargetRoot"),
        new(9, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(10, CoverageKind.ImplementedHere, "IssueRegressionTests.Issue010_ExplicitSingleFileRunKeepsFileSelectionAndViolationExitCode"),
        new(11, CoverageKind.OutOfScope, "cop init hook generation/install behavior not runnable in this regression test project"),
        new(12, CoverageKind.CoveredBy, "DeterminismAndScaleTests"),
        new(13, CoverageKind.CoveredBy, "DeterminismAndScaleTests"),
        new(14, CoverageKind.CoveredBy, "DeterminismAndScaleTests"),
        new(15, CoverageKind.CoveredBy, "CodebaseModelPopulationTests"),
        new(16, CoverageKind.CoveredBy, "DeterminismAndScaleTests"),
        new(17, CoverageKind.CoveredBy, "DeterminismAndScaleTests"),
        new(18, CoverageKind.CoveredBy, "EngineProviderIntegrationTests"),
        new(19, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(20, CoverageKind.CoveredBy, "EngineProviderIntegrationTests"),
        new(21, CoverageKind.OutOfScope, "closed as not-a-bug/design simplification"),
        new(22, CoverageKind.CoveredBy, "CodebaseModelPopulationTests"),
        new(23, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(24, CoverageKind.CoveredBy, "CodebaseModelPopulationTests"),
        new(25, CoverageKind.CoveredBy, "EngineProviderIntegrationTests"),
        new(26, CoverageKind.OutOfScope, "agent hook/tooling failure mode not runnable on win-x64 CI"),
        new(27, CoverageKind.OutOfScope, "cop init agent-hook setup is installation workflow coverage"),
        new(28, CoverageKind.OutOfScope, "win-arm64 packaging/provider load issue not runnable on win-x64 CI"),
        new(29, CoverageKind.OutOfScope, "feature request for cop init hook integration"),
        new(30, CoverageKind.CoveredBy, "CodebaseModelPopulationTests"),
        new(31, CoverageKind.CoveredBy, "CodebaseModelPopulationTests"),
        new(32, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(33, CoverageKind.CoveredBy, "EngineProviderIntegrationTests"),
        new(34, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(35, CoverageKind.CoveredBy, "EngineProviderIntegrationTests"),
        new(36, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(37, CoverageKind.ImplementedHere, "IssueRegressionTests.Issue037_SuccessfulForeachOutputExitsZero"),
        new(38, CoverageKind.ImplementedHere, "IssueRegressionTests.Issue038_BareTopLevelExpressionProducesOutput"),
        new(39, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(40, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(41, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(42, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(43, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(44, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(45, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(46, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(47, CoverageKind.CoveredBy, "EngineProviderIntegrationTests"),
        new(48, CoverageKind.CoveredBy, "CodebaseModelPopulationTests"),
        new(49, CoverageKind.CoveredBy, "LanguageFeatureExecutionTests"),
        new(50, CoverageKind.ImplementedHere, "IssueRegressionTests.Issue050_MethodsOnTypeCollectionFlattensPerMethod"),
        new(51, CoverageKind.ImplementedHere, "IssueRegressionTests.Issue051_VerifyAcceptsOverloadedFunctions"),
        new(52, CoverageKind.ImplementedHere, "IssueRegressionTests.Issue052_NamedViolationRuleIsRoutedThroughCheck"),
        new(53, CoverageKind.CoveredBy, "StructuralCheckPolicyTests"),
        new(54, CoverageKind.ImplementedHere, "SelfCheckStructureTests"),
        new(55, CoverageKind.ImplementedHere, "SelfCheckStructureTests.Issue055_CodePackageSourceVerifiesWithoutSelfImportDuplicates"),
        new(60, CoverageKind.ImplementedHere, "PythonCodebaseRegressionTests.Issue060_PythonParseReturnsCodebase; IssueRegressionTests.Issue060_PublishedPythonParseReturnsComposableCodebase"),
        new(61, CoverageKind.ImplementedHere, "IntrinsicArgumentRegressionTests.Issue061_VerifyRejectsIncompatibleIntrinsicArguments"),
        new(62, CoverageKind.ImplementedHere, "PackageNamespaceRegressionTests.Issue062_QualifiedPurePackageFunctionExecutes"),
        new(63, CoverageKind.ImplementedHere, "LazySourceLocationRegressionTests.Issue063_ToErrorResolvesLazySourceLocationWithoutPriorFieldReads"),
        new(65, CoverageKind.ImplementedHere, "IntrinsicLiteralRegressionTests.Issue065_FunctionCanReturnIntrinsicStringLiteral"),
        new(66, CoverageKind.ImplementedHere, "IssueRegressionTests.Issue066_PublishedHostExtractsCSharpStatementsWithMatchingProvider"),
        new(70, CoverageKind.ImplementedHere, "ProviderQueryRegressionTests.Issue070_CompoundJsonPropertyFilterPreservesRecords"),
        new(71, CoverageKind.ImplementedHere, "ProviderQueryRegressionTests.Issue071_ProcessProviderReceivesFilterAndIssue072IgnoredFilterRemainsCorrect"),
        new(72, CoverageKind.ImplementedHere, "ProviderQueryRegressionTests.Issue071_ProcessProviderReceivesFilterAndIssue072IgnoredFilterRemainsCorrect"),
        new(73, CoverageKind.ImplementedHere, "ProviderQueryRegressionTests.Issue073_JsonQueryableCountIsExact"),
        new(75, CoverageKind.ImplementedHere, "ProviderQueryRegressionTests.Issue075_CrossFilePredicatesUseLocalProviderAndPushBothFilters; DeferredProviderExecutionTests.ExistingProviderBinaries"),
        new(76, CoverageKind.ImplementedHere, "ProviderQueryRegressionTests.Issue076_OrderedLazyCollectionLastReturnsLastRecord"),
        new(78, CoverageKind.ImplementedHere, "ProviderQueryRegressionTests.Issue078_CSharpFileBasedAppDirectivesAreAccepted"),
        new(80, CoverageKind.ImplementedHere, "ProviderQueryRegressionTests.Issue080_PythonQuotedReturnAnnotationsAreAccepted; IssueRegressionTests.Issue080_PublishedPythonAcceptsQuotedReturnAnnotation"),
        new(83, CoverageKind.ImplementedHere, "IssueRegressionTests.Issue083_PublishedPythonClassCompoundStatementTerminates"),
        new(84, CoverageKind.ImplementedHere, "ForeachPipelineRegressionTests.Issue084_PipeSeparatedForeachCommandsProduceBothOutputs"),
        new(85, CoverageKind.ImplementedHere, "ToolchainCliIntegrationTests.ExplicitLocalFeed_DoesNotAttemptRemoteRestore"),
        new(86, CoverageKind.CoveredBy, "ForeachPipelineRegressionTests.Issue086_ThreePipeSeparatedForeachCommandsExecuteInOrder"),
        new(87, CoverageKind.ImplementedHere, "SiblingTypeVerifyRegressionTests.Issue087_VerifyResolvesSiblingParameterTypes"),
        new(88, CoverageKind.ImplementedHere, "ForeachPipelineRegressionTests.Issue088_MultilineCommandDoesNotSilentlyDropLiteralAndForeachOutput"),
        new(89, CoverageKind.ImplementedHere, "PublishedCSharpMetadataRegressionTests.Issue089_SelfContainedHostBindsFrameworkAndLocalCalls_WithoutInstalledDotnet"),
        new(90, CoverageKind.CoveredBy, "ToolchainCliIntegrationTests.ExplicitLocalFeed_DoesNotAttemptRemoteRestore (duplicate of #85)"),
        new(91, CoverageKind.CoveredBy, "RustFrontendBundleTests.Issue091_StructuralDiscoveryMaterializesOnlyHelperAndNotices; RustFrontendTests.Issue091_ArchiveSourcesRemainDeferredUntilRealSemanticDemand; RustFrontendTests.Issue091_LocalMethodWithFullStandardLibraryKeepsExactSelectedDeclaration; native project_ownership_does_not_consider_unrelated_sysroot_crates"),
        new(93, CoverageKind.ImplementedHere, "ReleasePackageCompatibilityTests"),
        new(94, CoverageKind.ImplementedHere, "ToolchainCliIntegrationTests.Issue094_ResolvedCompatibilityIsInformational_NotARepairWarning; ProviderDiagnosticTests"),
        new(95, CoverageKind.ImplementedHere, "CSharpModernRegressionTests.Issue095_CSharp14DeclarationsRunWithoutInstalledDotnet"),
        new(96, CoverageKind.ImplementedHere, "CSharpModernRegressionTests.Issue096_AssignmentOnlyCatchesAreNotEmpty_AndRealEmptyCatchesRemainVisible"),
        new(97, CoverageKind.ImplementedHere, "ToolchainCliIntegrationTests.Issue097_EmptyProject_WarnsOnceWithoutDroppingSourcesOrProjectEdges; ToolchainCliIntegrationTests.Issue097_NonEmptyMalformedProject_RemainsAnAnalysisError"),
        new(101, CoverageKind.ImplementedHere, "SelfCheckStructureTests.Issue101_EmptyTargetFrameworksPropertyRemainsVisibleToStructuralChecks"),
        new(103, CoverageKind.ImplementedHere, "SelfCheckStructureTests.Issue103_NamedDiagnosticTemplateRendersEveryType; NamedTemplateTests"),
        new(107, CoverageKind.ImplementedHere, "IssueRegressionTests.Issue107_ReplEvaluatesExpressionsBindingsAndCommands"),
        new(108, CoverageKind.ImplementedHere, "PackageDependencyRegressionTests"),
        new(111, CoverageKind.CoveredBy, "SelfCheckStructureTests.Issue111_CSharpChecksAcceptsCSharpParseResult"),
        new(112, CoverageKind.ImplementedHere, "SelfCheckStructureTests.Issue112_CSharpParseCanBePassedToCodebaseParameters"),
        new(113, CoverageKind.ImplementedHere, "SelfCheckStructureTests.Issue113_StringContainsAnyMatchesDocumentedSubstrings"),
        new(116, CoverageKind.ImplementedHere, "SelfCheckStructureTests.Issue116_ChainedSourceScopeFiltersPassStrictVerification; StructuralCheckPolicyTests.Issue116_ChainedWherePreservesSemanticElementType"),
        new(117, CoverageKind.ImplementedHere, "SelfCheckStructureTests.Issue117_PublishedCliPassesRepositorySelfChecks; IssueRegressionTests.Issue117_PublishedSelfChecksAnalyzeFixtureWithoutMissingMethod"),
        new(120, CoverageKind.ImplementedHere, "SelfCheckStructureTests.Issue054_120_AllSelfChecksPassStrictStructureWithApprovedFormattingChecks"),
        new(124, CoverageKind.ImplementedHere, "IssueRegressionTests.Issue124_PublishedVarCheckResolvesValueTypesAndProjects; SelfCheckStructureTests.Issue117_PublishedCliPassesRepositorySelfChecks"),
        new(127, CoverageKind.CoveredBy, "CrossLanguageQueryParityTests.CommonCallQueriesExecuteAgainstEverySourceLanguage; JavaScriptQueryParityTests.CallsTo_UsesSyntacticReceiverAndDecodedArgumentPositions_ColdAndWarm"),
        new(128, CoverageKind.ImplementedHere, "SelfCheckStructureTests.Issue128_CodePackageSourcePassesStrictStructure; StructuralCheckPolicyTests.Issue128_AllowsDiagnosticFormattingWithoutAllowingMessageBasedSelection; StrictVerificationApiRegressionTests.Issue128_StrictVerificationAcceptsParsedNamesAndDiagnosticData"),
        new(132, CoverageKind.ImplementedHere, "QualitySuiteOverloadRegressionTests.Issue132_OverloadedSuiteCompositionExecutesItsSelectedArity (PendingFix)"),
        new(134, CoverageKind.ImplementedHere, "FeedbackRegressionTests.Issue134_FilesPackageFilesProducesFileViolationsWhenImportedBeforeCode"),
        new(136, CoverageKind.ImplementedHere, "MethodShapeRegressionTests.Issue136_DuplicateShapesDoNotDemandDeferredBindingOrIgnoreLiteralDifferences"),
        new(137, CoverageKind.ImplementedHere, "OperationalSafetyChecksTests.Issue137_AsyncAwaitChecksInspectOwnedNestedAndReturnedExpressions"),
    ];

    [Test]
    public void TrackedIssues_AllHaveRegressionCoverageStatus()
    {
        var duplicates = Coverage.GroupBy(c => c.Issue).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        Assert.That(duplicates, Is.Empty, "Each issue must appear exactly once in the regression coverage index.");

        var coveredIssues = Coverage.Select(c => c.Issue).OrderBy(i => i).ToArray();
        Assert.That(coveredIssues, Is.EqualTo(Enumerable.Range(1, 55).Concat([60, 61, 62, 63, 65, 66, 70, 71, 72, 73, 75, 76, 78, 80, 83, 84, 85, 86, 87, 88, 89, 90, 91, 93, 94, 95, 96, 97, 101, 103, 107, 108, 111, 112, 113, 116, 117, 120, 124, 127, 128, 132, 134, 136, 137]).ToArray()),
            "Regression coverage index must cover the listed tracked issues, including #137.");

        var untracked = Coverage.Where(c => string.IsNullOrWhiteSpace(c.Detail)).Select(c => c.Issue).ToArray();
        Assert.That(untracked, Is.Empty, "Every issue must be ImplementedHere, CoveredBy(suiteName), or OutOfScope(reason).");

        var invalidOutOfScope = Coverage
            .Where(c => c.Kind == CoverageKind.OutOfScope)
            .Select(c => c.Issue)
            .Except([2, 7, 11, 21, 26, 27, 28, 29])
            .ToArray();
        Assert.That(invalidOutOfScope, Is.Empty, "Only explicitly non-runnable install/platform/init issues may be out of scope.");
    }
}
