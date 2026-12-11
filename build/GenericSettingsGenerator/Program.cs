using System;
using System.IO;
using System.Text;
using Synthetic.Platform.Host;

namespace Synthetic.Build.GenericSettingsGenerator
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            if (args.Length < 1 || string.IsNullOrWhiteSpace(args[0]))
            {
                Console.Error.WriteLine("Usage: GenericSettingsGenerator <output-json-path>");
                return 1;
            }

            string outputPath = Path.GetFullPath(args[0]);
            string? directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            string json = GenericSettingsDefaults.SerializeDefaultConfig();
            File.WriteAllText(outputPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return 0;
        }
    }
}
