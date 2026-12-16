using System;
using System.Collections.Generic;
using System.Linq;

namespace Synthetic.Platform.Geolocation
{
    /// <summary>
    /// Pure coordinate projection and candidate-filtering engine for Acquire Geolocation Anchor
    /// across loaded linked models and open unlinked project documents.
    /// </summary>
    public static class GeolocationAcquireEngine
    {
        /// <summary>
        /// Explicit confirmation message required when acquiring from an open unlinked project document.
        /// </summary>
        public const string UnlinkedModelConfirmationWarning =
            "Unlinked model — Shared Coordinates assumed identical";

        private const double DegreesToRadians = Math.PI / 180.0;
        private const double RadiansToDegrees = 180.0 / Math.PI;

        /// <summary>
        /// Filters enumerated candidates to those with a valid, schema-compatible saved anchor.
        /// </summary>
        public static IReadOnlyList<GeolocationAcquireCandidate> GetSelectableCandidates(
            IReadOnlyList<GeolocationAcquireCandidate>? candidates)
        {
            if (candidates == null || candidates.Count == 0)
            {
                return Array.Empty<GeolocationAcquireCandidate>();
            }

            return candidates
                .Where(c => c != null && c.HasValidAnchor)
                .ToList();
        }

        /// <summary>
        /// Acquires and projects a <see cref="GeolocationAnchor"/> from the specified candidate into
        /// the host project's coordinate frame.
        /// </summary>
        public static GeolocationAcquireOutcome AcquireFromCandidate(
            GeolocationReadContextOutcome hostContext,
            GeolocationAcquireCandidate candidate)
        {
            if (hostContext == null) throw new ArgumentNullException(nameof(hostContext));
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));

            if (candidate.HasReflection || candidate.LinkInstanceTransform.HasReflection)
            {
                return new GeolocationAcquireOutcome
                {
                    Succeeded = false,
                    ErrorMessage = $"Cannot acquire geolocation from mirrored link '{candidate.DocumentTitle}': mirrored transforms (HasReflection) are not supported."
                };
            }

            if (candidate.IsNewerSchemaVersion)
            {
                return new GeolocationAcquireOutcome
                {
                    Succeeded = false,
                    ErrorMessage = $"'{candidate.DocumentTitle}' stores a newer Geolocation Anchor (Schema v{candidate.StoredSchemaVersion} > v{GeolocationAnchor.CurrentSchemaVersion}) and cannot be acquired."
                };
            }

            if (!candidate.HasValidAnchor || candidate.StoredAnchor == null)
            {
                return new GeolocationAcquireOutcome
                {
                    Succeeded = false,
                    ErrorMessage = $"'{candidate.DocumentTitle}' does not have a valid saved Geolocation Anchor."
                };
            }

            GeolocationAnchor source = candidate.StoredAnchor;

            if (candidate.SourceKind == GeolocationSourceKind.OpenUnlinkedDocument)
            {
                GeolocationAnchor openAcquired = CloneWithSourceMetadata(
                    source,
                    candidate.DocumentTitle,
                    candidate.DocumentUniqueId,
                    needsRefinement: true);

                return new GeolocationAcquireOutcome
                {
                    Succeeded = true,
                    RequiresUnlinkedConfirmation = true,
                    WarningMessage = UnlinkedModelConfirmationWarning,
                    AcquiredAnchor = openAcquired
                };
            }

            if (candidate.IsSharedCoordinates)
            {
                GeolocationAnchor sharedAcquired = CloneWithSourceMetadata(
                    source,
                    candidate.DocumentTitle,
                    candidate.DocumentUniqueId,
                    needsRefinement: false);

                GeolocationVector3D linkRefInternal = new GeolocationVector3D(0.0, 0.0, source.ReferenceLevelInternalZFeet);
                GeolocationVector3D hostRefInternal = candidate.LinkInstanceTransform.OfPoint(linkRefInternal);
                sharedAcquired.ReferenceLevelInternalZFeet = hostRefInternal.Z;

                return new GeolocationAcquireOutcome
                {
                    Succeeded = true,
                    RequiresUnlinkedConfirmation = false,
                    AcquiredAnchor = sharedAcquired
                };
            }

            // Unshared linked model: 3-transform Shared chain T_hostTotal^-1 ∘ T_linkInst ∘ T_linkTotal
            GeolocationTransform3D sharedChain = hostContext.SharedToInternalTransform.Inverse
                .Multiply(candidate.LinkInstanceTransform)
                .Multiply(candidate.SharedToInternalTransform);

            GeolocationVector3D projectedAnchorShared = sharedChain.OfPoint(
                new GeolocationVector3D(source.AnchorSharedEastFeet, source.AnchorSharedNorthFeet, 0.0));

            double deltaLinkRad = (source.TrueNorthAngleDegrees - candidate.NativeTrueNorthDegrees) * DegreesToRadians;
            var linkTrueNorthVector = new GeolocationVector3D(-Math.Sin(deltaLinkRad), Math.Cos(deltaLinkRad), 0.0);
            GeolocationVector3D hostTrueNorthVector = sharedChain.OfVector(linkTrueNorthVector);
            double deltaHostDegrees = Math.Atan2(-hostTrueNorthVector.X, hostTrueNorthVector.Y) * RadiansToDegrees;
            double projectedTrueNorthDegrees = hostContext.NativeTrueNorthDegrees + deltaHostDegrees;

            GeolocationVector3D linkAnchorInternal = candidate.SharedToInternalTransform.OfPoint(
                new GeolocationVector3D(source.AnchorSharedEastFeet, source.AnchorSharedNorthFeet, 0.0));
            GeolocationVector3D linkRefInternalPt = new GeolocationVector3D(
                linkAnchorInternal.X,
                linkAnchorInternal.Y,
                source.ReferenceLevelInternalZFeet);
            GeolocationVector3D hostRefInternalPt = candidate.LinkInstanceTransform.OfPoint(linkRefInternalPt);

            IReadOnlyList<LotBoundaryPolygon> projectedLots = ProjectLotBoundaries(source.LotBoundaries, sharedChain);

            GeolocationAnchor unsharedAcquired = source.Clone();
            unsharedAcquired.SchemaVersion = GeolocationAnchor.CurrentSchemaVersion;
            unsharedAcquired.AnchorSharedEastFeet = projectedAnchorShared.X;
            unsharedAcquired.AnchorSharedNorthFeet = projectedAnchorShared.Y;
            unsharedAcquired.TrueNorthAngleDegrees = projectedTrueNorthDegrees;
            unsharedAcquired.ReferenceLevelInternalZFeet = hostRefInternalPt.Z;
            unsharedAcquired.LotBoundaries = projectedLots;
            unsharedAcquired.NeedsRefinement = true;
            unsharedAcquired.Provenance = string.IsNullOrWhiteSpace(source.Provenance) ? "Acquired" : source.Provenance;
            unsharedAcquired.SourceModelTitle = candidate.DocumentTitle;
            unsharedAcquired.SourceDocumentUniqueId = candidate.DocumentUniqueId;
            unsharedAcquired.SavedUtc = null;
            unsharedAcquired.NativeBaseline = null;

            return new GeolocationAcquireOutcome
            {
                Succeeded = true,
                RequiresUnlinkedConfirmation = false,
                AcquiredAnchor = unsharedAcquired
            };
        }

        private static GeolocationAnchor CloneWithSourceMetadata(
            GeolocationAnchor source,
            string sourceModelTitle,
            string? sourceDocumentUniqueId,
            bool needsRefinement)
        {
            GeolocationAnchor clone = source.Clone();
            clone.SchemaVersion = GeolocationAnchor.CurrentSchemaVersion;
            clone.LotBoundaries = CloneLotBoundaries(source.LotBoundaries);
            clone.NeedsRefinement = needsRefinement;
            clone.Provenance = string.IsNullOrWhiteSpace(source.Provenance) ? "Acquired" : source.Provenance;
            clone.SourceModelTitle = sourceModelTitle;
            clone.SourceDocumentUniqueId = sourceDocumentUniqueId;
            clone.SavedUtc = null;
            clone.NativeBaseline = null;
            return clone;
        }

        private static IReadOnlyList<LotBoundaryPolygon> CloneLotBoundaries(IReadOnlyList<LotBoundaryPolygon>? polygons)
        {
            return TransformLotBoundaries(polygons, v => new LotBoundaryVertex(v.EastFeet, v.NorthFeet));
        }

        private static IReadOnlyList<LotBoundaryPolygon> ProjectLotBoundaries(
            IReadOnlyList<LotBoundaryPolygon>? polygons,
            GeolocationTransform3D sharedChain)
        {
            return TransformLotBoundaries(polygons, v =>
            {
                GeolocationVector3D p = sharedChain.OfPoint(new GeolocationVector3D(v.EastFeet, v.NorthFeet, 0.0));
                return new LotBoundaryVertex(p.X, p.Y);
            });
        }

        private static IReadOnlyList<LotBoundaryPolygon> TransformLotBoundaries(
            IReadOnlyList<LotBoundaryPolygon>? polygons,
            Func<LotBoundaryVertex, LotBoundaryVertex> mapVertex)
        {
            if (polygons == null || polygons.Count == 0)
            {
                return Array.Empty<LotBoundaryPolygon>();
            }

            var transformed = new List<LotBoundaryPolygon>(polygons.Count);
            foreach (LotBoundaryPolygon poly in polygons)
            {
                if (poly == null) continue;
                IReadOnlyList<LotBoundaryVertex> sourceVertices = poly.Vertices ?? Array.Empty<LotBoundaryVertex>();
                var vertices = new LotBoundaryVertex[sourceVertices.Count];
                for (int i = 0; i < sourceVertices.Count; i++)
                {
                    vertices[i] = mapVertex(sourceVertices[i]);
                }

                transformed.Add(new LotBoundaryPolygon
                {
                    Id = poly.Id,
                    Name = poly.Name,
                    Vertices = vertices
                });
            }

            return transformed;
        }
    }
}
