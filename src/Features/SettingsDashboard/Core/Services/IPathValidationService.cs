using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Synthetic.Features.SettingsDashboard.Services
{
    /// <summary>
    /// Validates whether configured file system or UNC directory paths are currently accessible.
    /// </summary>
    public interface IPathValidationService
    {
        /// <summary>
        /// Checks whether every path in <paramref name="paths"/> exists and is accessible.
        /// </summary>
        /// <param name="paths">The directory paths to check.</param>
        /// <param name="cancellationToken">Cancellation token.</param>
        /// <returns><c>true</c> if all paths are accessible; otherwise <c>false</c>.</returns>
        Task<bool> AreAllPathsAccessibleAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Default <see cref="IPathValidationService"/> checking directory existence via <see cref="Directory.Exists(string)"/>.
    /// </summary>
    public sealed class DirectoryPathValidationService : IPathValidationService
    {
        /// <inheritdoc />
        public Task<bool> AreAllPathsAccessibleAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
        {
            if (paths == null || paths.Count == 0)
            {
                return Task.FromResult(true);
            }

            List<string> distinctPaths = paths
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct()
                .ToList();

            return Task.Run(() =>
            {
                foreach (string path in distinctPaths)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        return false;
                    }

                    try
                    {
                        if (!Directory.Exists(path))
                        {
                            return false;
                        }
                    }
                    catch (Exception)
                    {
                        // Inaccessible, unauthorized, or malformed filesystem/UNC paths must report false rather than throwing during pre-flight path checks.
                        return false;
                    }
                }

                return true;
            }, cancellationToken);
        }
    }
}
