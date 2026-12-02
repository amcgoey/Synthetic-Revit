using System;
using Synthetic.Features.MaterialManagement.Settings;
using Synthetic.Features.MaterialManagement.ViewModels;
using Synthetic.Features.SettingsDashboard.Services;
using Synthetic.Features.SettingsDashboard.ViewModels;
using Synthetic.Features.SettingsDashboard.Views;
using Synthetic.Features.StandardsManagement.Settings;
using Synthetic.Features.StandardsManagement.ViewModels;
using Synthetic.Features.ViewManagement.Settings;
using Synthetic.Features.Worksets.Services;
using Synthetic.Features.Worksets.Settings;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Features.Worksets.ViewModels;
using Synthetic.Features.DetailItemFactory.Adapters;
using Synthetic.Features.DetailItemFactory.Settings;
using Synthetic.Features.DetailItemFactory.Views;
using Synthetic.Features.ShadowStudy.Adapters;
using Synthetic.Features.ShadowStudy.Settings;
using Synthetic.Features.ShadowStudy.Views;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;

namespace Synthetic.Platform.Host
{
    /// <summary>
    /// Host composition root wiring all synchronized settings modules and Settings Dashboard tabs
    /// into <see cref="SettingsModuleRegistry"/> and <see cref="SettingsTabRegistry"/>.
    /// </summary>
    public static class HostSettingsRegistrar
    {
        private static readonly object _registrationLock = new object();
        private static bool _registered;

        /// <summary>
        /// Idempotently registers all 8 synchronized settings modules and all 9 ordered Settings Dashboard tabs.
        /// Safe to call repeatedly from <see cref="App.OnStartup"/> and test fixture setups.
        /// </summary>
        public static void EnsureRegistered()
        {
            lock (_registrationLock)
            {
                if (_registered)
                {
                    return;
                }

                // 8 synced SettingsModuleDescriptors (excluding SyncSettings)
                SettingsModuleRegistry.Register(WorksetSettings.Name, () => new WorksetSettings().Defaults());
                SettingsModuleRegistry.Register(ViewAutoNumSettings.Name, () => new ViewAutoNumSettings().Defaults());
                SettingsModuleRegistry.Register(MaterialLibrarySettings.Name, () => new MaterialLibrarySettings().Defaults());
                SettingsModuleRegistry.Register(ProjectMaterialSettings.Name, () => new ProjectMaterialSettings().Defaults());
                SettingsModuleRegistry.Register(FileUtilitySettings.Name, () => new FileUtilitySettings().Defaults());
                SettingsModuleRegistry.Register(StandardsSettings.Name, () => new StandardsSettings().Defaults());
                SettingsModuleRegistry.Register(DetailItemFactorySettings.Name, () => new DetailItemFactorySettings().Defaults());
                SettingsModuleRegistry.Register(ShadowStudySettings.Name, () => new ShadowStudySettings().Defaults());

                // 9 ordered SettingsTabDescriptors
                SettingsTabRegistry.Register((doc, hwnd) => new WorksetSettingsViewModel(
                    new RevitSettingModuleStore(doc),
                    draft => LaunchWorksetWizard(doc, draft, hwnd)));
                SettingsTabRegistry.Register((doc, hwnd) => CreateViewAutoNumSettingsViewModel(doc, hwnd));
                SettingsTabRegistry.Register((doc, hwnd) => new MaterialLibraryViewModel(
                    new RevitSettingModuleStore(doc),
                    new WindowsFolderDialogService(hwnd)));
                SettingsTabRegistry.Register((doc, hwnd) => new ProjectMaterialsViewModel(
                    new RevitSettingModuleStore(doc),
                    settings => settings.GetResolvedPath(doc),
                    () => doc.IsValidObject,
                    () => doc.IsModelInCloud,
                    new WindowsFolderDialogService(hwnd)));
                SettingsTabRegistry.Register((doc, hwnd) => new FileUtilitySettingsViewModel(
                    new RevitSettingModuleStore(doc),
                    new WindowsFolderDialogService(),
                    new WindowsUserPromptService(),
                    new SettingsDashboardDialogService(hwnd)));
                SettingsTabRegistry.Register((doc, hwnd) => new StandardsSettingsViewModel(
                    new RevitSettingModuleStore(doc),
                    new WindowsFileDialogService()), typeof(StandardsSettingsView));
                SettingsTabRegistry.Register((doc, hwnd) => RevitDetailItemFactoryAdapter.CreateSettingsViewModel(doc, hwnd), typeof(DetailItemFactorySettingsView));
                SettingsTabRegistry.Register((doc, hwnd) => RevitShadowStudyAdapter.CreateSettingsViewModel(doc, hwnd), typeof(ShadowStudySettingsView));
                SettingsTabRegistry.Register((doc, hwnd) => new SyncSettingsViewModel(
                    new RevitSettingModuleStore(doc),
                    new WindowsFileDialogService(),
                    new WindowsUserPromptService()), typeof(SyncSettingsView));

                _registered = true;
            }
        }

        private static ViewAutoNumSettingsViewModel CreateViewAutoNumSettingsViewModel(
            Autodesk.Revit.DB.Document doc,
            System.IntPtr mainWindowHandle)
        {
            return new ViewAutoNumSettingsViewModel(
                new RevitSettingModuleStore(doc),
                draftSettings =>
                {
                    var wizardVm = new ViewAutoNumWizardViewModel(
                        draftSettings,
                        () => ViewAutoNumSettingsExtensions.GetAnnotationFamilyNames(doc),
                        familyName => ViewAutoNumSettingsExtensions.GetAnnotationTypeNames(doc, familyName),
                        (familyName, typeName) => ViewAutoNumSettingsExtensions.GetGridSpacingParameterNames(doc, familyName, typeName));
                    var wizardWindow = new ViewAutoNumWizardWindow(mainWindowHandle)
                    {
                        DataContext = wizardVm
                    };

                    if (wizardWindow.ShowDialog() == true)
                    {
                        return new ViewAutoNumSettings(
                            wizardVm.SelectedFamily,
                            wizardVm.SelectedType,
                            wizardVm.XGridName,
                            wizardVm.YGridName);
                    }

                    return null;
                },
                settings => settings.IsValid(doc));
        }

        private static WorksetSettings? LaunchWorksetWizard(
            Autodesk.Revit.DB.Document doc,
            WorksetSettings draftSettings,
            IntPtr mainWindowHandle)
        {
            WorksetWizardSourceContext sourceContext = WorksetWizardSourceResolver.Resolve(doc, draftSettings);
            var wizardVM = new WorksetWizardViewModel(
                draftSettings,
                sourceContext,
                new WindowsFileDialogService(),
                new ExcelWorksetWorkbookReader(),
                isDashboardMode: true);

            WorksetWizardResult? wizardResult = null;
            wizardVM.CloseRequested += result => wizardResult = result;

            var wizardWindow = new WorksetWizardWindow(mainWindowHandle)
            {
                DataContext = wizardVM
            };

            if (wizardWindow.ShowDialog() == true && wizardResult?.Confirmed == true && wizardResult.Settings != null)
            {
                return wizardResult.Settings;
            }

            return null;
        }
    }
}
