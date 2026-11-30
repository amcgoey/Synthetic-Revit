using System;
using Synthetic.Features.Worksets.Utilities;
using Synthetic.Platform.IO;

namespace Synthetic.Features.Worksets.Settings
{
    /// <summary>
    /// Excel-coupled workset loading helpers for <see cref="WorksetSettings"/>.
    /// </summary>
    public static class WorksetSettingsExtensions
    {
        /// <summary>
        /// Loads workset configurations from the Excel file specified in <paramref name="settings"/>.
        /// </summary>
        /// <returns>A <see cref="WorksetUtil"/> containing loaded workset configurations, or <c>null</c> if unavailable.</returns>
        public static WorksetUtil? WorksetsByExcel(this WorksetSettings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            WorksetUtil? worksetUtil = null;
            if (settings.FileExists())
            {
                string? path = settings.FullPath();
                string? worksetGroup = settings.WorksetGroup;

                if (path != null)
                {
                    Excel excel = new Excel(path, worksetGroup);
                    excel.ReadExcel();

                    if (excel.cells != null)
                    {
                        worksetUtil = new WorksetUtil(excel.cells);
                    }
                }
            }
            return worksetUtil;
        }
    }
}
