using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Synthetic.Features.ShadowStudy.Settings;
using Synthetic.Platform.Host;
using Synthetic.Platform.IO;
using Synthetic.Platform.Settings;
using SyntheticTests.Helpers;

namespace SyntheticTests.Architecture
{
    /// <summary>
    /// Single-parse Roslyn + XML/JSON Architecture Fitness Tests enforcing all 14
    /// <see cref="FitnessRule"/> gates (9 global 0%-allowlist rules and 5 bi-directionally
    /// ratcheted type-level rules) across <c>src/</c> and <c>tests/</c>.
    /// </summary>
    [TestFixture]
    [ArchitectureTest]
    public class ArchitectureFitnessTests
    {
        private ArchitectureWorkspaceSnapshot? _snapshot;

        private ArchitectureWorkspaceSnapshot Snapshot =>
            _snapshot ?? throw new InvalidOperationException("ArchitectureWorkspaceSnapshot was not initialized in [OneTimeSetUp].");

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            string projectRoot = TestPathHelper.GetProjectRoot();
            _snapshot = ArchitectureWorkspaceSnapshot.GetShared(projectRoot);
            TestContext.WriteLine(
                $"ArchitectureWorkspaceSnapshot loaded {_snapshot.SourceFiles.Count} .cs, {_snapshot.XamlFiles.Count} .xaml, and {_snapshot.ProjectAndBuildFiles.Count} build files in {_snapshot.LoadDuration.TotalMilliseconds:F1} ms (CURRENT_LATEST_VERSION={_snapshot.CurrentLatestVersion}).");
        }

        [Test]
        public void FitnessRuleEnum_DefinesAllFourteenStronglyTypedGates()
        {
            FitnessRule[] values = (FitnessRule[])Enum.GetValues(typeof(FitnessRule));
            Assert.AreEqual(14, values.Length);

            var expectedNames = new[]
            {
                nameof(FitnessRule.CoLocatedPartitionLayout),
                nameof(FitnessRule.CorePurityAndZeroPreprocessor),
                nameof(FitnessRule.FourBandDependencyGraph),
                nameof(FitnessRule.DomainGraduationThreshold),
                nameof(FitnessRule.RibbonConfigIntegrity),
                nameof(FitnessRule.SettingsRegistryTemplateParity),
                nameof(FitnessRule.TestCategoryAndLegacyMockRatchet),
                nameof(FitnessRule.InteractiveSliceSeamPurity),
                nameof(FitnessRule.TransactionPlacement),
                nameof(FitnessRule.TransactionFailureGuard),
                nameof(FitnessRule.ExternalEventAndDialogPurity),
                nameof(FitnessRule.SingleSchemaExtensibleStorage),
                nameof(FitnessRule.WorkstationSecretGovernance),
                nameof(FitnessRule.PlatformRevitHelperGuard)
            };

            CollectionAssert.AreEquivalent(expectedNames, values.Select(v => v.ToString()).ToList());
            Assert.GreaterOrEqual(Snapshot.CurrentLatestVersion, 2027);
            Assert.IsNotEmpty(Snapshot.SourceFiles);
        }

        [Test]
        public void Rule01_CoLocatedPartitionLayout_EnforcesThreeRootLayoutAndThemedViews()
        {
            IReadOnlyList<string> violations = ArchitectureFitnessRules.EvaluateCoLocatedPartitionLayout(Snapshot);
            Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));
        }

        [Test]
        public void Rule02_CorePurityAndZeroPreprocessor_EnforcesPureCoreAndLatestBaseline()
        {
            Assembly coreAssembly = typeof(RibbonItemFilter).Assembly;
            Assembly fileUtilAssembly = typeof(FileUtil).Assembly;
            Assert.AreSame(coreAssembly, fileUtilAssembly);

            Assembly logicTestsAssembly = typeof(ArchitectureFitnessTests).Assembly;
            IReadOnlyList<string> violations = ArchitectureFitnessRules.EvaluateCorePurityAndZeroPreprocessor(
                Snapshot,
                coreAssembly,
                logicTestsAssembly);

            Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));
        }

        [Test]
        public void Rule03_FourBandDependencyGraph_EnforcesAcyclicBandBoundariesAcrossCSharpAndXaml()
        {
            IReadOnlyList<string> violations = ArchitectureFitnessRules.EvaluateFourBandDependencyGraph(Snapshot);
            Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));
        }

        [Test]
        public void Rule04_DomainGraduationThreshold_PassesVacuouslyOrEnforcesMultiSliceThreshold()
        {
            IReadOnlyList<string> violations = ArchitectureFitnessRules.EvaluateDomainGraduationThreshold(Snapshot);
            Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));
        }

        [Test]
        public void Rule05_RibbonConfigIntegrity_ResolvesAllCommandClassesAndPngAssetsViaRoslyn()
        {
            IReadOnlyList<string> violations = ArchitectureFitnessRules.EvaluateRibbonConfigIntegrity(Snapshot);
            Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));
        }

        [Test]
        public void Rule06_SettingsRegistryTemplateParity_EnforcesOneToOneParityAndCoreDefaultsRoundTrip()
        {
            IReadOnlyList<string> violations = ArchitectureFitnessRules.EvaluateSettingsRegistryTemplateParity(Snapshot);
            Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));

            Config? templateConfig = Config.ByJson(Snapshot.SettingsTemplate.RawJson);
            Assert.IsNotNull(templateConfig);
            Assert.IsNotNull(templateConfig.settings);
            Assert.IsFalse(templateConfig.Contains(SettingsModuleKeys.Sync), "SyntheticSettings.template.json must exclude SyncSettings.");

            foreach (string key in Snapshot.SettingsTemplate.SettingsKeys)
            {
                Assert.IsTrue(templateConfig.Contains(key), $"Config.ByJson lost template key '{key}'.");
            }

            ShadowStudySettings fromTemplate = templateConfig.GetSettings<ShadowStudySettings>(ShadowStudySettings.Name);
            ShadowStudySettings coreDefaults = new ShadowStudySettings().Defaults();
            Assert.IsTrue(fromTemplate.IsValid());
            Assert.IsTrue(
                JToken.DeepEquals(JObject.FromObject(coreDefaults), JObject.FromObject(fromTemplate)),
                "ShadowStudySettings defaults in Synthetic.Core must match SyntheticSettings.template.json.");

            var coreConfig = new Config().Defaults(new[]
            {
                new KeyValuePair<string, Func<ISettingModule>>(ShadowStudySettings.Name, () => new ShadowStudySettings().Defaults())
            });
            Config roundTripped = Config.ByJson(JsonConvert.SerializeObject(coreConfig, Formatting.Indented));
            ShadowStudySettings roundTrippedShadow = roundTripped.GetSettings<ShadowStudySettings>(ShadowStudySettings.Name);
            Assert.IsTrue(roundTrippedShadow.IsValid());
            Assert.AreEqual(coreDefaults.DefaultTimeIncrementMinutes, roundTrippedShadow.DefaultTimeIncrementMinutes);
        }

        [Test]
        public void Rule07_TestCategoryAndLegacyMockRatchet_EnforcesTypedCategoriesRetiredSymbolsAndExactCeiling()
        {
            IReadOnlyList<string> violations = ArchitectureFitnessRules.EvaluateTestCategoryAndLegacyMockRatchet(Snapshot);
            Assert.IsEmpty(violations, string.Join(Environment.NewLine, violations));
        }

        [Test]
        public void AllowlistRegistries_HaveZeroEntriesForExemplarSlicesDiagnosticsAndGlobalRules()
        {
            IReadOnlyList<string> integrityErrors = ArchitectureAllowlists.ValidateRegistryIntegrity(
                ArchitectureAllowlists.TransitionalSpecBacklog,
                ArchitectureAllowlists.DormantBoyScoutAllowlist);

            Assert.IsEmpty(integrityErrors, string.Join(Environment.NewLine, integrityErrors));

            foreach (string zeroSlice in ArchitectureAllowlists.ExemplarZeroAllowlistSlices)
            {
                Assert.AreEqual(
                    0,
                    ArchitectureAllowlists.AllEntries.Count(e => string.Equals(e.Slice, zeroSlice, StringComparison.Ordinal)),
                    $"Slice '{zeroSlice}' must have 0 allowlist entries.");
            }
        }

        [Test]
        public void Rule08_InteractiveSliceSeamPurity_EnforcesUniformSeamPurityAndBiDirectionalRatchet()
        {
            IReadOnlyList<string> failures = ArchitectureFitnessRules.EvaluateInteractiveSliceSeamPurity(Snapshot);
            Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
        }

        [Test]
        public void Rule09_TransactionPlacement_EnforcesPermittedRolesAndBiDirectionalRatchet()
        {
            IReadOnlyList<string> failures = ArchitectureFitnessRules.EvaluateTransactionPlacement(Snapshot);
            Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
        }

        [Test]
        public void Rule10_TransactionFailureGuard_EnforcesPerTransactionFailureGuardsAndBiDirectionalRatchet()
        {
            IReadOnlyList<string> failures = ArchitectureFitnessRules.EvaluateTransactionFailureGuard(Snapshot);
            Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
        }

        [Test]
        public void Rule11_ExternalEventAndDialogPurity_EnforcesPurityAndBiDirectionalRatchet()
        {
            IReadOnlyList<string> failures = ArchitectureFitnessRules.EvaluateExternalEventAndDialogPurity(Snapshot);
            Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
        }

        [Test]
        public void Rule12_SingleSchemaExtensibleStorage_EnforcesPlatformSettingsOwnershipAndBiDirectionalRatchet()
        {
            IReadOnlyList<string> failures = ArchitectureFitnessRules.EvaluateSingleSchemaExtensibleStorage(Snapshot);
            Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));
        }

        [Test]
        public void Rule13_WorkstationSecretGovernance_EnforcesZeroSecretsInSettingsModulesAndDefaults()
        {
            IReadOnlyList<string> failures = ArchitectureFitnessRules.EvaluateWorkstationSecretGovernance(Snapshot);
            Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));

            WorkspaceSourceFile settingsModuleFile = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/ShadowStudy/Core/Settings/BadSecretSettings.cs",
                @"
using Synthetic.Platform.Settings;
namespace Synthetic.Features.ShadowStudy.Settings
{
    public sealed class NestedCredentialConfig
    {
        public string GoogleMapsApiKey { get; set; } = string.Empty;
        public string ClientSecret { get; set; } = string.Empty;
    }

    public sealed class BadSecretSettings : ISettingModule
    {
        public string ModuleKey => ""ShadowStudy"";
        public string? AuthToken { get; set; }
        public NestedCredentialConfig Nested { get; set; } = new NestedCredentialConfig();
        public bool IsValid() => true;
    }
}");
            const string badJson = @"{ ""Settings"": { ""ShadowStudy"": { ""ApiKey"": ""abc"", ""Password"": ""123"" } } }";
            var badTemplate = new SettingsTemplateSnapshot(
                string.Empty,
                badJson,
                JObject.Parse(badJson),
                new[] { "ShadowStudy" });

            var badSnapshot = ArchitectureWorkspaceSnapshot.CreateSyntheticForTest(
                2027,
                new[] { settingsModuleFile },
                settingsTemplate: badTemplate);

            IReadOnlyList<string> badViolations = ArchitectureFitnessRules.EvaluateWorkstationSecretGovernance(badSnapshot);
            Assert.IsTrue(badViolations.Any(v => v.Contains("AuthToken")), string.Join(Environment.NewLine, badViolations));
            Assert.IsTrue(badViolations.Any(v => v.Contains("GoogleMapsApiKey")), string.Join(Environment.NewLine, badViolations));
            Assert.IsTrue(badViolations.Any(v => v.Contains("ClientSecret")), string.Join(Environment.NewLine, badViolations));
            Assert.IsTrue(badViolations.Any(v => v.Contains("Settings.ShadowStudy.ApiKey")), string.Join(Environment.NewLine, badViolations));
            Assert.IsTrue(badViolations.Any(v => v.Contains("Settings.ShadowStudy.Password")), string.Join(Environment.NewLine, badViolations));
            Assert.IsFalse(badViolations.Any(v => v.Contains("ModuleKey")), "ISettingModule.ModuleKey must be excluded.");
        }

        [Test]
        public void Rule14_PlatformRevitHelperGuard_BansIntegerValueAndDirectElementIdCreationOutsideExclusions()
        {
            IReadOnlyList<string> failures = ArchitectureFitnessRules.EvaluatePlatformRevitHelperGuard(Snapshot);
            Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));

            WorkspaceSourceFile badSrc = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/ShadowStudy/Addin/BadHelperUsage.cs",
                @"
using Autodesk.Revit.DB;
using RevitDB = Autodesk.Revit.DB;
using RevitElemId = Autodesk.Revit.DB.ElementId;
namespace Synthetic.Features.ShadowStudy
{
    public sealed class BadHelperUsage
    {
        public string ReadAndCreate(ElementId id, ElementId? maybeId)
        {
            int direct = id.IntegerValue;
            string chained = id.IntegerValue.ToString();
            int? nullConditional = maybeId?.IntegerValue;
            ElementId created1 = new ElementId(1);
            ElementId created2 = new Autodesk.Revit.DB.ElementId(2);
            ElementId created3 = new RevitDB.ElementId(3);
            ElementId created4 = new RevitElemId(4);
#if REVIT2023
            int branchVal = id.IntegerValue;
            ElementId branchId = new ElementId(branchVal);
#else
            long branchVal = id.Value;
#endif
            return nameof(BadHelperUsage.IntegerValue) + direct + chained + nullConditional + created1 + created2 + created3 + created4 + branchVal;
        }
        public int IntegerValue => 0;
    }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile badTest = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Tests,
                "Features/ShadowStudy/Revit/BadHelperRevitTests.cs",
                @"
using Autodesk.Revit.DB;
namespace SyntheticTests.Features.ShadowStudy
{
    public sealed class BadHelperRevitTests
    {
        public void Check(ElementId id)
        {
            int v = id.IntegerValue;
            ElementId other = new ElementId(v);
        }
    }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile allowedPlatform = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Platform/Revit/Addin/AllowedHelper.cs",
                @"
using Autodesk.Revit.DB;
namespace Synthetic.Platform.Revit
{
    public static class AllowedHelper
    {
        public static long ToLong(ElementId id) => id.IntegerValue;
        public static ElementId FromInt(int value) => new ElementId(value);
    }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile allowedAutoTagger = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/AutoTagger/Addin/DormantHelper.cs",
                @"
using Autodesk.Revit.DB;
namespace Synthetic.Features.AutoTagger
{
    public static class DormantHelper
    {
        public static long Read(ElementId id) => id.IntegerValue;
        public static ElementId Make(int value) => new ElementId(value);
    }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile allowedNameofOnly = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/SheetIndex/Core/NameofOnly.cs",
                @"
namespace Synthetic.Features.SheetIndex
{
    public sealed class NameofOnly
    {
        public int IntegerValue { get; set; }
        public string PropName => nameof(NameofOnly.IntegerValue);
    }
}",
                currentLatestVersion: 2027);

            var syntheticSnapshot = ArchitectureWorkspaceSnapshot.CreateSyntheticForTest(
                2027,
                new[] { badSrc, badTest, allowedPlatform, allowedAutoTagger, allowedNameofOnly });

            IReadOnlyList<string> badViolations = ArchitectureFitnessRules.EvaluatePlatformRevitHelperGuard(syntheticSnapshot);
            string combined = string.Join(Environment.NewLine, badViolations);

            Assert.IsTrue(badViolations.Any(v => v.Contains("BadHelperUsage.cs:11")), combined);
            Assert.IsTrue(badViolations.Any(v => v.Contains("BadHelperUsage.cs:12")), combined);
            Assert.IsTrue(badViolations.Any(v => v.Contains("BadHelperUsage.cs:13")), combined);
            Assert.IsTrue(badViolations.Any(v => v.Contains("BadHelperUsage.cs:14")), combined);
            Assert.IsTrue(badViolations.Any(v => v.Contains("BadHelperUsage.cs:15")), combined);
            Assert.IsTrue(badViolations.Any(v => v.Contains("BadHelperUsage.cs:16")), combined);
            Assert.IsTrue(badViolations.Any(v => v.Contains("BadHelperUsage.cs:17")), combined);
            Assert.IsTrue(badViolations.Any(v => v.Contains("BadHelperUsage.cs:19")), combined);
            Assert.IsTrue(badViolations.Any(v => v.Contains("BadHelperUsage.cs:20")), combined);
            Assert.IsTrue(badViolations.Any(v => v.Contains("BadHelperRevitTests.cs:9")), combined);
            Assert.IsTrue(badViolations.Any(v => v.Contains("BadHelperRevitTests.cs:10")), combined);

            Assert.IsFalse(badViolations.Any(v => v.Contains("BadHelperUsage.cs:24")), "nameof(...) must be excluded: " + combined);
            Assert.IsFalse(badViolations.Any(v => v.Contains("NameofOnly.cs")), "nameof(...) must pass: " + combined);
            Assert.IsFalse(badViolations.Any(v => v.Contains("AllowedHelper.cs")), "src/Platform/Revit/Addin/ must be excluded: " + combined);
            Assert.IsFalse(badViolations.Any(v => v.Contains("DormantHelper.cs")), "src/Features/AutoTagger/ must be excluded: " + combined);
        }

        [Test]
        public void Rule14_PlatformRevitHelperGuard_BansIFamilyLoadOptionsImplementationsOutsideExclusions()
        {
            WorkspaceSourceFile directSrc = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/ShadowStudy/Addin/DirectLoadOptions.cs",
                @"
using Autodesk.Revit.DB;
using RevitDB = Autodesk.Revit.DB;
using LoadOptsAlias = Autodesk.Revit.DB.IFamilyLoadOptions;
namespace Synthetic.Features.ShadowStudy
{
    public sealed class DirectOptions : IFamilyLoadOptions { }
    public sealed class FullyQualifiedOptions : Autodesk.Revit.DB.IFamilyLoadOptions { }
    public sealed class NamespaceAliasedOptions : RevitDB.IFamilyLoadOptions { }
    public sealed class TypeAliasedOptions : LoadOptsAlias { }
    public sealed class GlobalQualifiedOptions : global::Autodesk.Revit.DB.IFamilyLoadOptions { }
    public sealed class OuterContainer
    {
        public abstract class NestedBaseOptions : IFamilyLoadOptions { }
        public sealed class NestedSiblingDerived : NestedBaseOptions { }
    }
    public sealed class ExternalNestedDerived : OuterContainer.NestedBaseOptions { }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile partialPartA = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/SheetIndex/Addin/PartialOptions.PartA.cs",
                @"
namespace Synthetic.Features.SheetIndex
{
    public partial class PartialOptions { }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile partialPartB = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/SheetIndex/Addin/PartialOptions.PartB.cs",
                @"
using Autodesk.Revit.DB;
namespace Synthetic.Features.SheetIndex
{
    public partial class PartialOptions : IFamilyLoadOptions { }
    public sealed class DerivedFromPartialOptions : PartialOptions { }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile conditionalSrc = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/Worksets/Addin/ConditionalOptions.cs",
                @"
using Autodesk.Revit.DB;
namespace Synthetic.Features.Worksets
{
#if REVIT2023
    public class ConditionalOptions : IFamilyLoadOptions { }
#else
    public class ConditionalOptions { }
#endif
    public sealed class DerivedFromConditionalOptions : ConditionalOptions { }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile crossAreaTest = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Tests,
                "Features/ShadowStudy/Revit/CrossAreaLoadOptionsTests.cs",
                @"
using Synthetic.Features.ShadowStudy;
namespace SyntheticTests.Features.ShadowStudy
{
    public sealed class DerivedInTestsFromSrc : DirectOptions { }
    public sealed class DerivedInTestsFromNestedSrc : OuterContainer.NestedBaseOptions { }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile autoTaggerTest = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Tests,
                "Features/AutoTagger/Revit/AutoTaggerLoadOptionsTests.cs",
                @"
using Autodesk.Revit.DB;
namespace SyntheticTests.Features.AutoTagger
{
    public sealed class AutoTaggerTestOptions : IFamilyLoadOptions { }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile allowedPlatform = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Platform/Revit/Addin/AllowedLoadOptions.cs",
                @"
using Autodesk.Revit.DB;
namespace Synthetic.Platform.Revit
{
    public sealed class AllowedPlatformOptions : IFamilyLoadOptions { }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile allowedAutoTaggerSrc = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/AutoTagger/Addin/DormantLoadOptions.cs",
                @"
using Autodesk.Revit.DB;
namespace Synthetic.Features.AutoTagger
{
    public sealed class DormantSrcOptions : IFamilyLoadOptions { }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile unrelatedOption = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/SheetIndex/Core/UnrelatedOptions.cs",
                @"
namespace Synthetic.Features.SheetIndex
{
    public interface IFamilyLoadOptions { }
    public sealed class LocalUnrelatedOptions : IFamilyLoadOptions { }
}",
                currentLatestVersion: 2027);

            var syntheticSnapshot = ArchitectureWorkspaceSnapshot.CreateSyntheticForTest(
                2027,
                new[]
                {
                    directSrc,
                    partialPartA,
                    partialPartB,
                    conditionalSrc,
                    crossAreaTest,
                    autoTaggerTest,
                    allowedPlatform,
                    allowedAutoTaggerSrc,
                    unrelatedOption
                });

            IReadOnlyList<string> violations = ArchitectureFitnessRules.EvaluatePlatformRevitHelperGuard(syntheticSnapshot);
            string combined = string.Join(Environment.NewLine, violations);

            Assert.IsTrue(violations.Any(v => v.Contains("DirectOptions") && v.Contains("DirectLoadOptions.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("FullyQualifiedOptions") && v.Contains("DirectLoadOptions.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("NamespaceAliasedOptions") && v.Contains("DirectLoadOptions.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("TypeAliasedOptions") && v.Contains("DirectLoadOptions.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("GlobalQualifiedOptions") && v.Contains("DirectLoadOptions.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("NestedBaseOptions") && v.Contains("DirectLoadOptions.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("NestedSiblingDerived") && v.Contains("DirectLoadOptions.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("ExternalNestedDerived") && v.Contains("DirectLoadOptions.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("PartialOptions") && v.Contains("PartialOptions.PartB.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("DerivedFromPartialOptions") && v.Contains("PartialOptions.PartB.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("ConditionalOptions") && v.Contains("ConditionalOptions.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("DerivedFromConditionalOptions") && v.Contains("ConditionalOptions.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("DerivedInTestsFromSrc") && v.Contains("CrossAreaLoadOptionsTests.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("DerivedInTestsFromNestedSrc") && v.Contains("CrossAreaLoadOptionsTests.cs")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("AutoTaggerTestOptions") && v.Contains("AutoTaggerLoadOptionsTests.cs")), combined);

            Assert.IsFalse(violations.Any(v => v.Contains("AllowedLoadOptions.cs")), "src/Platform/Revit/Addin/ must be excluded: " + combined);
            Assert.IsFalse(violations.Any(v => v.Contains("DormantLoadOptions.cs")), "src/Features/AutoTagger/ must be excluded: " + combined);
            Assert.IsFalse(violations.Any(v => v.Contains("UnrelatedOptions.cs")), "Non-Revit IFamilyLoadOptions must be excluded: " + combined);
        }

        [Test]
        public void Rule14_PlatformRevitHelperGuard_BansRawCheckoutWorksetsCallsOutsideExclusions()
        {
            WorkspaceSourceFile badSrc = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/ShadowStudy/Addin/BadCheckoutUsage.cs",
                @"
using Autodesk.Revit.DB;
using RevitDB = Autodesk.Revit.DB;
using WorksharingAlias = Autodesk.Revit.DB.WorksharingUtils;
namespace Synthetic.Features.ShadowStudy
{
    public sealed class BadCheckoutUsage
    {
        public void Run(Document doc, System.Collections.Generic.ISet<WorksetId> ids)
        {
            WorksharingUtils.CheckoutWorksets(doc, ids);
            Autodesk.Revit.DB.WorksharingUtils.CheckoutWorksets(doc, ids);
            global::Autodesk.Revit.DB.WorksharingUtils.CheckoutWorksets(doc, ids);
            RevitDB.WorksharingUtils.CheckoutWorksets(doc, ids);
            WorksharingAlias.CheckoutWorksets(doc, ids);
#if REVIT2023
            WorksharingUtils.CheckoutWorksets(doc, ids);
#endif
        }
        public string SafeName() => nameof(WorksharingUtils.CheckoutWorksets);
    }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile badStaticImportSrc = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/SheetIndex/Addin/StaticImportCheckout.cs",
                @"
using Autodesk.Revit.DB;
using static Autodesk.Revit.DB.WorksharingUtils;
namespace Synthetic.Features.SheetIndex
{
    public sealed class StaticImportCheckout
    {
        public void Run(Document doc, System.Collections.Generic.ISet<WorksetId> ids)
        {
            CheckoutWorksets(doc, ids);
        }
    }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile autoTaggerTest = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Tests,
                "Features/AutoTagger/Revit/AutoTaggerCheckoutTests.cs",
                @"
using Autodesk.Revit.DB;
namespace SyntheticTests.Features.AutoTagger
{
    public sealed class AutoTaggerCheckoutTests
    {
        public void Check(Document doc, System.Collections.Generic.ISet<WorksetId> ids)
        {
            WorksharingUtils.CheckoutWorksets(doc, ids);
        }
    }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile allowedPlatform = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Platform/Revit/Addin/AllowedCheckout.cs",
                @"
using Autodesk.Revit.DB;
namespace Synthetic.Platform.Revit
{
    public static class AllowedCheckout
    {
        public static void Run(Document doc, System.Collections.Generic.ISet<WorksetId> ids)
        {
            WorksharingUtils.CheckoutWorksets(doc, ids);
        }
    }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile allowedAutoTaggerSrc = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/AutoTagger/Addin/DormantCheckout.cs",
                @"
using Autodesk.Revit.DB;
namespace Synthetic.Features.AutoTagger
{
    public static class DormantCheckout
    {
        public static void Run(Document doc, System.Collections.Generic.ISet<WorksetId> ids)
        {
            WorksharingUtils.CheckoutWorksets(doc, ids);
        }
    }
}",
                currentLatestVersion: 2027);

            WorkspaceSourceFile unrelatedCall = ArchitectureWorkspaceSnapshot.CreateSyntheticSourceFile(
                SourceArea.Src,
                "Features/SheetIndex/Core/UnrelatedCheckout.cs",
                @"
namespace Synthetic.Features.SheetIndex
{
    public static class OtherHelper
    {
        public static void CheckoutWorksets() { }
    }
    public sealed class Caller
    {
        public void Run() => OtherHelper.CheckoutWorksets();
    }
}",
                currentLatestVersion: 2027);

            var syntheticSnapshot = ArchitectureWorkspaceSnapshot.CreateSyntheticForTest(
                2027,
                new[]
                {
                    badSrc,
                    badStaticImportSrc,
                    autoTaggerTest,
                    allowedPlatform,
                    allowedAutoTaggerSrc,
                    unrelatedCall
                });

            IReadOnlyList<string> violations = ArchitectureFitnessRules.EvaluatePlatformRevitHelperGuard(syntheticSnapshot);
            string combined = string.Join(Environment.NewLine, violations);

            Assert.IsTrue(violations.Any(v => v.Contains("BadCheckoutUsage.cs:11")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("BadCheckoutUsage.cs:12")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("BadCheckoutUsage.cs:13")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("BadCheckoutUsage.cs:14")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("BadCheckoutUsage.cs:15")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("BadCheckoutUsage.cs:17")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("StaticImportCheckout.cs:10")), combined);
            Assert.IsTrue(violations.Any(v => v.Contains("AutoTaggerCheckoutTests.cs:9")), combined);

            Assert.IsFalse(violations.Any(v => v.Contains("BadCheckoutUsage.cs:20")), "nameof(...) must be excluded: " + combined);
            Assert.IsFalse(violations.Any(v => v.Contains("AllowedCheckout.cs")), "src/Platform/Revit/Addin/ must be excluded: " + combined);
            Assert.IsFalse(violations.Any(v => v.Contains("DormantCheckout.cs")), "src/Features/AutoTagger/ must be excluded: " + combined);
            Assert.IsFalse(violations.Any(v => v.Contains("UnrelatedCheckout.cs")), "Unrelated CheckoutWorksets must be excluded: " + combined);
        }

        [Test]
        public void ViewTemplateLookupGuard_RejectsBareResolveElementIdForViewTemplateParameters()
        {
            IReadOnlyList<string> failures = ArchitectureFitnessRules.EvaluateViewTemplateLookupGuard(Snapshot);
            Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));

            const string badSnippet = @"
using Autodesk.Revit.DB;
public class BadTemplateLookup
{
    public ElementId Resolve(Parameter param, dynamic identityService, dynamic valModel, Document doc)
    {
        if (param.Id.Value == (long)BuiltInParameter.VIEW_TEMPLATE || param.Id.Value == (long)BuiltInParameter.DEFAULT_VIEW_TEMPLATE)
        {
            return identityService.ResolveElementId(valModel, doc);
        }
        return ElementId.InvalidElementId;
    }
}";
            var badTree = Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(badSnippet);
            IReadOnlyList<string> badViolations = ArchitectureFitnessRules.EvaluateViewTemplateLookupGuard(badTree, "BadTemplateLookup.cs");
            Assert.IsNotEmpty(badViolations, "Bare ResolveElementId for VIEW_TEMPLATE / DEFAULT_VIEW_TEMPLATE must be rejected.");
        }
    }
}
