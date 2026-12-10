using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Synthetic.Features.SettingsDashboard.ViewModels;
using Synthetic.Features.SettingsDashboard.Views;
using Synthetic.Features.ShadowStudy.Commands;
using Synthetic.Features.ShadowStudy.Models;
using Synthetic.Features.ShadowStudy.Settings;
using Synthetic.Features.ShadowStudy.ViewModels;
using Synthetic.Features.ShadowStudy.Views;
using Synthetic.Platform.Host;
using Synthetic.Platform.Settings;
using Synthetic.Platform.UI;
using SyntheticTests.Fixtures;
using SyntheticTests.Helpers;

namespace SyntheticTests.Features.ShadowStudy
{
    /// <summary>
    /// Live Revit STA smoke tests verifying ribbon command resolution, Settings Dashboard tab composition,
    /// and WPF binding/resource cleanliness for the <c>ShadowStudy</c> feature slice.
    /// </summary>
    [TestFixture]
    [RevitSmokeTest]
    public class ShadowStudySmokeRevitTests
    {
        private UIApplication? _uiapp;
        private int _initialDocCount;
        private bool _previousSuppressUi;
        private bool _previousSuppressDiskFallback;

        [OneTimeSetUp]
        public void OneTimeSetUp(UIApplication uiapp)
        {
            _uiapp = uiapp;
            HostSettingsRegistrar.EnsureRegistered();
            TestWorkerJournalMarker.EnsureWritten(uiapp);
            _initialDocCount = uiapp.Application.Documents.Size;
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            if (_uiapp?.Application != null)
            {
                Assert.AreEqual(
                    _initialDocCount,
                    _uiapp.Application.Documents.Size,
                    "ShadowStudySmokeRevitTests leaked open Revit document(s).");
            }
        }

        [SetUp]
        public void SetUp()
        {
            _previousSuppressUi = ProgressCoordinator.SuppressUI;
            _previousSuppressDiskFallback = SettingsRuntimeOptions.SuppressFirmwideDiskFallback;
            ProgressCoordinator.SuppressUI = true;
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = true;
            SettingsManager.ClearCache();
        }

        [TearDown]
        public void TearDown()
        {
            SettingsManager.ClearCache();
            ProgressCoordinator.SuppressUI = _previousSuppressUi;
            SettingsRuntimeOptions.SuppressFirmwideDiskFallback = _previousSuppressDiskFallback;
        }

        [Test]
        public void RibbonCommand_CmdShadowStudy_ResolvesInAddinAssemblyAndRibbonConfig()
        {
            Type cmdType = typeof(CmdShadowStudy);
            Assert.IsTrue(typeof(IExternalCommand).IsAssignableFrom(cmdType));
            Assert.AreEqual("Synthetic.Features.ShadowStudy.Commands.CmdShadowStudy", cmdType.FullName);

            string configPath = Path.Combine(TestPathHelper.GetProjectRoot(), "src", "Assets", "ribbon_config.json");
            Assert.IsTrue(File.Exists(configPath), $"Expected ribbon_config.json at '{configPath}'.");

            JObject config = JObject.Parse(File.ReadAllText(configPath));
            var registeredClasses = new HashSet<string>(
                config.SelectTokens("$..class")
                    .Select(t => t.Value<string>() ?? string.Empty),
                StringComparer.Ordinal);

            Assert.IsTrue(registeredClasses.Contains(cmdType.FullName!), $"Expected '{cmdType.FullName}' in ribbon_config.json.");
        }

        [Test]
        public void SettingsDashboardWindow_ShadowStudyTab_RendersWithoutIOExceptionOrBindingErrors()
        {
            Assert.IsNotNull(_uiapp, "Revit UIApplication context should not be null.");
            HostSettingsRegistrar.EnsureRegistered();

            Document? doc = null;
            SettingsDashboardWindow? window = null;

            using (var harness = new WpfBindingSmokeHarness())
            {
                try
                {
                    doc = _uiapp!.Application.NewProjectDocument(UnitSystem.Imperial);
                    IntPtr ownerHandle = _uiapp.MainWindowHandle;

                    var modules = SettingsTabRegistry.Tabs
                        .Select(tab => tab.CreateViewModel(doc, ownerHandle))
                        .ToList();
                    var dashboardVm = new SettingsDashboardViewModel(modules, () => doc.IsValidObject);
                    ISettingModuleViewModel? shadowTab = dashboardVm.SettingModules
                        .FirstOrDefault(m => string.Equals(m.ModuleName, "Shadow Study", StringComparison.Ordinal));
                    Assert.IsNotNull(shadowTab, "Expected 'Shadow Study' tab in SettingsDashboardViewModel.");
                    Assert.IsInstanceOf<ShadowStudySettingsViewModel>(shadowTab);

                    window = new SettingsDashboardWindow(ownerHandle)
                    {
                        DataContext = dashboardVm
                    };
                    window.Show();

                    dashboardVm.SelectedModule = shadowTab;
                    window.UpdateLayout();
                    Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Loaded, new Action(() => { }));
                    Assert.IsTrue(window.IsVisible, "SettingsDashboardWindow should remain visible on the Shadow Study tab.");

                    harness.AssertNoBindingErrors("SettingsDashboardWindow Shadow Study tab");
                }
                finally
                {
                    if (window != null)
                    {
                        window.DataContext = null;
                        window.Close();
                    }

                    if (doc != null && doc.IsValidObject)
                    {
                        doc.Close(false);
                    }
                }
            }
        }

        [Test]
        public void ShadowStudyViews_ConstructShowAndBindInSta_WithoutIOExceptionOrBindingErrors()
        {
            Assert.IsNotNull(_uiapp, "Revit UIApplication context should not be null.");
            IntPtr ownerHandle = _uiapp!.MainWindowHandle;

            using (var harness = new WpfBindingSmokeHarness())
            {
                // 1. ShadowStudyWindow
                var adapter = new FakeShadowStudyAdapter();
                adapter.EligibleViews.Add(new ShadowStudyViewItem
                {
                    Id = "view-1",
                    Name = "Level 1 - Floor Plan",
                    ViewType = "FloorPlan",
                    IsCropped = false,
                    Warnings =
                    {
                        new ShadowStudyViewWarningBadge
                        {
                            Code = "Uncropped",
                            Label = "Uncropped View",
                            Description = "Crop View is off."
                        }
                    }
                });
                var folderDialog = new FakeFolderDialogService();
                var studyVm = new ShadowStudyViewModel(adapter, folderDialog, new DateTime(2026, 6, 21));
                studyVm.ExportRangeMode = ShadowStudyExportRangeMode.SelectedViews;
                WpfBindingSmokeHarness.ExerciseWindow(new ShadowStudyWindow(ownerHandle) { DataContext = studyVm }, clearDataContextOnClose: true);

                // 2. ShadowStudySettingsView hosted inside an STA Window
                var stored = new ShadowStudySettings
                {
                    UserPresets = new List<ShadowStudyPresetModel>
                    {
                        new ShadowStudyPresetModel
                        {
                            Name = "Smoke Preset",
                            Dates = new List<ShadowStudyPresetDateSpec>
                            {
                                new ShadowStudyPresetDateSpec
                                {
                                    AstronomicalEvent = AstronomicalEventKind.SummerSolstice
                                }
                            }
                        }
                    }
                };
                var settingsVm = new ShadowStudySettingsViewModel(
                    () => stored,
                    s => stored = s.DeepClone(),
                    () => { },
                    () => true);
                var settingsView = new ShadowStudySettingsView { DataContext = settingsVm };
                var hostWindow = new Window
                {
                    Title = "ShadowStudySettingsView Smoke Host",
                    Content = settingsView,
                    Width = 540,
                    Height = 680,
                    ShowInTaskbar = false
                };
                RevitWindowHelper.SetOwner(hostWindow, ownerHandle);
                WpfBindingSmokeHarness.ExerciseWindow(hostWindow, clearDataContextOnClose: true);

                harness.AssertNoBindingErrors("ShadowStudy views");
            }
        }

        [Test]
        public void ShadowStudyWindow_CompactHeight_KeepsExportAndCancelFooterWithinWindowBounds()
        {
            Assert.IsNotNull(_uiapp, "Revit UIApplication context should not be null.");
            IntPtr ownerHandle = _uiapp!.MainWindowHandle;

            var adapter = new FakeShadowStudyAdapter
            {
                ActiveView = null
            };
            adapter.EligibleViews.Add(new ShadowStudyViewItem
            {
                Id = "v1",
                Name = "Level 1",
                ViewType = "FloorPlan",
                IsCropped = true
            });

            var folderDialog = new FakeFolderDialogService();
            var vm = new ShadowStudyViewModel(adapter, folderDialog);
            vm.OutputFolder = @"C:\Temp\ShadowOut";
            vm.FilteredViews[0].IsSelected = true;

            var window = new ShadowStudyWindow(ownerHandle) { DataContext = vm };
            try
            {
                Assert.AreEqual(ResizeMode.CanResizeWithGrip, window.ResizeMode);

                var rootGrid = window.Content as System.Windows.Controls.Grid;
                Assert.IsNotNull(rootGrid);

                rootGrid!.Measure(new Size(640, 520));
                rootGrid.Arrange(new Rect(0, 0, 640, 520));
                rootGrid.UpdateLayout();

                System.Windows.Controls.Button? exportButton = FindButtonByContent(rootGrid, "Export");
                System.Windows.Controls.Button? cancelButton = FindButtonByContent(rootGrid, "Cancel");
                Assert.IsNotNull(exportButton, "Export button must exist in ShadowStudyWindow.");
                Assert.IsNotNull(cancelButton, "Cancel button must exist in ShadowStudyWindow.");

                System.Windows.Point exportBottomRight = exportButton!.TranslatePoint(
                    new System.Windows.Point(exportButton.RenderSize.Width, exportButton.RenderSize.Height),
                    rootGrid);
                Assert.LessOrEqual(exportBottomRight.Y, 520.5,
                    "Pinned Export footer button must remain visible inside compact 520px content bounds without clipping.");

                var mainScroller = window.FindName("MainScrollViewer") as System.Windows.Controls.ScrollViewer;
                Assert.IsNotNull(mainScroller, "MainScrollViewer must exist in ShadowStudyWindow.");
                Assert.Greater(mainScroller!.ScrollableHeight, 0.0,
                    "MainScrollViewer must provide vertical scrolling when sections exceed compact window height.");

                System.Windows.Controls.ListBox? viewsListBox = FindFirstOfType<System.Windows.Controls.ListBox>(rootGrid);
                Assert.IsNotNull(viewsListBox);
                var wheelArgs = new System.Windows.Input.MouseWheelEventArgs(
                    System.Windows.Input.Mouse.PrimaryDevice,
                    Environment.TickCount,
                    -120)
                {
                    RoutedEvent = UIElement.PreviewMouseWheelEvent,
                    Source = viewsListBox
                };
                viewsListBox!.RaiseEvent(wheelArgs);
                rootGrid.UpdateLayout();

                Assert.IsTrue(wheelArgs.Handled, "Boundary mouse-wheel event on inner ListBox must be forwarded to MainScrollViewer.");
                Assert.Greater(mainScroller.VerticalOffset, 0.0, "MainScrollViewer must scroll downward when wheel rolls over non-overflowing inner ListBox.");
            }
            finally
            {
                window.DataContext = null;
                window.Close();
            }
        }

        private static T? FindFirstOfType<T>(DependencyObject parent) where T : DependencyObject
        {
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is T typed)
                {
                    return typed;
                }

                T? nested = FindFirstOfType<T>(child);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }

        private static System.Windows.Controls.Button? FindButtonByContent(DependencyObject parent, string expectedContent)
        {
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is System.Windows.Controls.Button btn && string.Equals(btn.Content as string, expectedContent, StringComparison.Ordinal))
                {
                    return btn;
                }

                System.Windows.Controls.Button? nested = FindButtonByContent(child, expectedContent);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }
    }
}
