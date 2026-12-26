using System;
using System.Collections.Generic;
using System.IO;
using YTSubConverter.Shared.Formats;
using YTSubConverter.Shared.Util;

namespace YTSubConverter.Shared
{
    public static class CommandLineHandler
    {
        public static void Handle(string[] args, ITextMeasurer textMeasurer)
        {
            Arguments parsedArgs = ParseArguments(args);
            if (parsedArgs == null)
                return;

            if (!File.Exists(parsedArgs.SourceFilePath))
            {
                Console.WriteLine("Specified source file not found");
                return;
            }

            try
            {
                SubtitleDocument sourceDoc = SubtitleDocument.Load(parsedArgs.SourceFilePath);
                SubtitleDocument destinationDoc = SubtitleDocument.Convert(
                    sourceDoc,
                    Path.GetExtension(parsedArgs.DestinationFilePath),
                    parsedArgs.ForVisualization,
                    textMeasurer
                );
                if (destinationDoc is YttDocument yttDoc)
                {
                    yttDoc.SamiTags = parsedArgs.SamiTags;
                    yttDoc.FadeShadowCutoff = parsedArgs.FadeShadowCutoff;
                }

                destinationDoc.Save(parsedArgs.DestinationFilePath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error occurred: {ex.Message}");
            }
        }

        private static Arguments ParseArguments(string[] args)
        {
            Arguments parsedArgs = new();

            List<string> filePaths = [];
            foreach (string arg in args)
            {
                if (arg.StartsWith("-"))
                {
                    switch (arg)
                    {
                        case "--visual":
                            parsedArgs.ForVisualization = true;
                            break;

                        case "--sami":
                            parsedArgs.SamiTags = true;
                            break;

                        case "--fade-shadow":
                            parsedArgs.FadeShadowCutoff = 40;
                            break;

                        default:
                            if (arg.StartsWith("--fade-shadow=") && int.TryParse(arg.Substring("--fade-shadow=".Length), out int cutoff))
                                parsedArgs.FadeShadowCutoff = Math.Max(0, Math.Min(100, cutoff));

                            break;
                    }
                }
                else
                {
                    filePaths.Add(arg);
                }
            }

            if (filePaths.Count == 0)
            {
                Console.WriteLine("Please specify a source file.");
                return null;
            }

            if (filePaths.Count > 2)
            {
                Console.WriteLine("Too many file paths specified.");
                return null;
            }

            parsedArgs.SourceFilePath = PathUtil.ToSafePath(filePaths[0]);
            if (filePaths.Count == 1)
            {
                string destinationExtension =
                    Path.GetExtension(parsedArgs.SourceFilePath).ToLower() switch
                    {
                        ".sbv" => ".srt",
                        ".ytt" => ".reverse.ass",
                        ".srv3" => ".ass",
                        ".json3" => ".ass",
                        _ => ".ytt"
                    };
                parsedArgs.DestinationFilePath = PathUtil.ToSafePath(Path.ChangeExtension(parsedArgs.SourceFilePath, destinationExtension));
            }
            else
            {
                parsedArgs.DestinationFilePath = PathUtil.ToSafePath(filePaths[1]);
            }

            return parsedArgs;
        }

        private class Arguments
        {
            public bool ForVisualization
            {
                get;
                set;
            }

            /// <summary>
            /// Experimental: SAMI tags for bold/italic/underline in the mobile app (see <see cref="YttDocument.SamiTags"/>)
            /// </summary>
            public bool SamiTags
            {
                get;
                set;
            }

            /// <summary>
            /// --fade-shadow[=percent]: no shadow trail on fades (see <see cref="YttDocument.FadeShadowCutoff"/>)
            /// </summary>
            public int? FadeShadowCutoff
            {
                get;
                set;
            }

            public string SourceFilePath
            {
                get;
                set;
            }

            public string DestinationFilePath
            {
                get;
                set;
            }
        }

    }
}
