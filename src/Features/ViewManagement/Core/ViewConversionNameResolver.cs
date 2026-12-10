using System;
using System.Collections.Generic;

namespace Synthetic.Features.ViewManagement
{
    /// <summary>
    /// Resolves unique view names case-insensitively against existing target-type views
    /// (including view templates) and tracks names allocated across a conversion batch.
    /// </summary>
    public sealed class ViewConversionNameResolver
    {
        private readonly HashSet<string> _usedNames;

        /// <summary>
        /// Initializes a new <see cref="ViewConversionNameResolver"/> seeded with existing target-type view names.
        /// </summary>
        /// <param name="existingNames">Existing view names (including view templates) of the target view type.</param>
        public ViewConversionNameResolver(IEnumerable<string>? existingNames)
        {
            _usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existingNames == null)
            {
                return;
            }

            foreach (string name in existingNames)
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    _usedNames.Add(name);
                }
            }
        }

        /// <summary>
        /// Resolves a unique view name for <paramref name="baseName"/>, appending
        /// <c>" ({collisionTag})_{suffix}"</c> starting at <c>1</c> on collision,
        /// and reserves the resolved name for subsequent calls in the same batch.
        /// </summary>
        public string ResolveUniqueName(string baseName, string collisionTag)
        {
            if (string.IsNullOrWhiteSpace(baseName))
            {
                throw new ArgumentException("Base view name cannot be null or whitespace.", nameof(baseName));
            }

            if (string.IsNullOrWhiteSpace(collisionTag))
            {
                throw new ArgumentException("Collision tag cannot be null or whitespace.", nameof(collisionTag));
            }

            if (_usedNames.Add(baseName))
            {
                return baseName;
            }

            int suffix = 1;
            while (true)
            {
                string candidate = $"{baseName} ({collisionTag})_{suffix}";
                if (_usedNames.Add(candidate))
                {
                    return candidate;
                }
                suffix++;
            }
        }
    }
}
