//
// (C) Copyright 2003-2019 by Autodesk, Inc.
//
// Permission to use, copy, modify, and distribute this software in
// object code form for any purpose and without fee is hereby granted,
// provided that the above copyright notify appears in all copies and
// that both that copyright notify and the limited warranty and
// restricted rights notify below appear in all supporting
// documentation.
//
// AUTODESK PROVIDES THIS PROGRAM "AS IS" AND WITH ALL FAULTS.
// AUTODESK SPECIFICALLY DISCLAIMS ANY IMPLIED WARRANTY OF
// MERCHANTABILITY OR FITNESS FOR A PARTICULAR USE. AUTODESK, INC.
// DOES NOT WARRANT THAT THE OPERATION OF THE PROGRAM WILL BE
// UNINTERRUPTED OR ERROR FREE.
//
// Use, duplication, or disclosure by the U.S. Government is subject to
// restrictions set forth in FAR 52.227-19 (Commercial Computer
// Software - Restricted Rights) and DFAR 252.227-7013(c)(1)(ii)
// (Rights in Technical Data and Computer Software), as applicable.
//

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.ExtensibleStorage;

namespace Synthetic.Platform.Revit
{
    /// <summary>
    /// Utility methods for interacting with Revit Extensible Storage.
    /// </summary>
    public class StorageUtil
    {
        /// <summary>
        /// Returns true if any extensible storage exists in the document, false otherwise.
        /// </summary>
        public static bool DoesAnyStorageExist(Document doc)
        {
            IList<Schema> schemas = Schema.ListSchemas();
            if (schemas.Count == 0)
            {
                return false;
            }

            foreach (Schema schema in schemas)
            {
                List<ElementId> ids = ElementsWithStorage(doc, schema);
                if (ids.Count > 0)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Purges entities of the given schemas from <paramref name="document"/>, deletes now-empty
        /// <see cref="DataStorage"/> containers, and optionally erases the schemas from the document.
        /// </summary>
        /// <param name="schemas">Schemas to purge.</param>
        /// <param name="document">Document to perform the cleanup in.</param>
        /// <param name="eraseSchemaFromDocument">
        /// When <c>true</c>, invokes <see cref="Document.EraseSchemaAndAllEntities"/> after single-document
        /// entity and empty <see cref="DataStorage"/> cleanup. Defaults to <c>false</c>.
        /// </param>
        /// <returns>A structured <see cref="StoragePurgeOutcome"/> summarizing purged schemas, counts, and errors.</returns>
        public static StoragePurgeOutcome PurgeSchema(
            IEnumerable<Schema> schemas,
            Document document,
            bool eraseSchemaFromDocument = false)
        {
            if (schemas == null) throw new ArgumentNullException(nameof(schemas));
            if (document == null) throw new ArgumentNullException(nameof(document));

            var outcome = new StoragePurgeOutcome();
            List<Schema> targetSchemas = schemas
                .Where(s => s != null && s.IsValidObject)
                .GroupBy(s => s.GUID)
                .Select(g => g.First())
                .ToList();

            if (targetSchemas.Count == 0)
            {
                return outcome;
            }

            document.ExecuteCommittedBatchGroup("Purge Extensible Storage", () =>
            {
                try
                {
                    document.ExecuteTransaction("Delete Extensible Storage Entities", FailurePipelines.ObserveOnly(), () =>
                    {
                        foreach (Schema schema in targetSchemas)
                        {
                            if (!schema.WriteAccessGranted())
                            {
                                outcome.Errors.Add($"Write access denied for schema '{schema.SchemaName}' ({schema.GUID}).");
                                continue;
                            }

                            int deletedForSchema = 0;
                            List<ElementId> ids = ElementsWithStorage(document, schema);
                            foreach (ElementId id in ids)
                            {
                                Element? element = document.GetElement(id);
                                if (element == null)
                                {
                                    continue;
                                }

                                if (element.DeleteEntity(schema))
                                {
                                    outcome.DeletedEntityCount++;
                                    deletedForSchema++;
                                }

                                if (element is DataStorage && element.GetEntitySchemaGuids().Count == 0)
                                {
                                    document.Delete(element.Id);
                                    outcome.DeletedDataStorageCount++;
                                }
                            }

                            if (deletedForSchema > 0 && !outcome.PurgedSchemas.Contains(schema.SchemaName))
                            {
                                outcome.PurgedSchemas.Add(schema.SchemaName);
                            }
                        }
                    });
                }
                catch (Exception ex)
                {
                    string error = $"Entity cleanup failed in '{document.Title}': {ex.Message}";
                    outcome.Errors.Add(error);
                    Debug.WriteLine($"[StorageUtil.PurgeSchema] {error}");
                }

                if (eraseSchemaFromDocument)
                {
                    try
                    {
                        document.ExecuteTransaction("Erase Extensible Storage Schemas", FailurePipelines.ObserveOnly(), () =>
                        {
                            foreach (Schema schema in targetSchemas)
                            {
                                if (!schema.WriteAccessGranted())
                                {
                                    continue;
                                }

                                document.EraseSchemaAndAllEntities(schema);

                                if (!outcome.ErasedDocumentSchemas.Contains(schema.SchemaName))
                                {
                                    outcome.ErasedDocumentSchemas.Add(schema.SchemaName);
                                }

                                if (!outcome.PurgedSchemas.Contains(schema.SchemaName))
                                {
                                    outcome.PurgedSchemas.Add(schema.SchemaName);
                                }
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        string error = $"Schema erasure failed in '{document.Title}': {ex.Message}";
                        outcome.Errors.Add(error);
                        Debug.WriteLine($"[StorageUtil.PurgeSchema] {error}");
                    }
                }
            });

            return outcome;
        }

        /// <summary>
        /// Gets the schemas that have elements in the given document.
        /// </summary>
        /// <param name="doc">An Autodesk Revit Document object.</param>
        /// <returns>List of schemas in the document.</returns>
        public static List<Schema>? GetDocumentSchemas(Document doc)
        {
            IList<Schema> schemas = Schema.ListSchemas();
            List<Schema> docSchemas = new List<Schema>();
            if (schemas.Count == 0)
            {
                return null;
            }

            foreach (Schema schema in schemas)
            {
                List<ElementId> ids = ElementsWithStorage(doc, schema);
                if (ids.Count > 0)
                {
                    docSchemas.Add(schema);
                }
            }

            return docSchemas;
        }

        /// <summary>
        /// Returns a formatted string containing schema guids and element info for all elements
        /// containing extensible storage.
        /// </summary>
        public static string GetElementStringWithAllSchemas(Document doc)
        {
            StringBuilder sBuilder = new StringBuilder();
            IList<Schema> schemas = Schema.ListSchemas();
            if (schemas.Count == 0)
            {
                return "No schemas or storage.";
            }

            foreach (Schema schema in schemas)
            {
                sBuilder.Append(GetElementStringWithSchema(doc, schema));
            }
            return sBuilder.ToString();
        }

        private static string GetElementStringWithSchema(Document doc, Schema schema)
        {
            StringBuilder sBuilder = new StringBuilder();
            sBuilder.AppendLine("Schema: " + schema.GUID.ToString() + ", " + schema.SchemaName);
            List<ElementId> elementsofSchema = ElementsWithStorage(doc, schema);
            if (elementsofSchema.Count == 0)
            {
                sBuilder.AppendLine("No elements.");
            }
            else
            {
                foreach (ElementId id in elementsofSchema)
                {
                    sBuilder.AppendLine(PrintElementInfo(id, doc));
                }
            }
            return sBuilder.ToString();
        }

        private static List<ElementId> ElementsWithStorage(Document doc, Schema schema)
        {
            List<ElementId> ids = new List<ElementId>();
            FilteredElementCollector collector = new FilteredElementCollector(doc);
            collector.WherePasses(new ExtensibleStorageFilter(schema.GUID));
            ids.AddRange(collector.ToElementIds());
            return ids;
        }

        private static string PrintElementInfo(ElementId id, Document document)
        {
            Element element = document.GetElement(id);
            string retval = element.Id.ToString() + ", " + element.Name + ", " + element.GetType().FullName;
            Debug.WriteLine(retval);
            return retval;
        }
    }
}
