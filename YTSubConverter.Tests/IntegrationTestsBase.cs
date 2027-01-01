using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using NUnit.Framework;

namespace YTSubConverter.Tests
{
    public abstract class IntegrationTestsBase
    {
        protected static string DllFolderPath => Path.GetDirectoryName(new Uri(Assembly.GetExecutingAssembly().CodeBase).AbsolutePath);

        // Fixture files may be checked out with CRLF while the converter
        // writes LF (or vice versa); compare content, not line endings.
        protected static string NormalizeLineEndings(string text) => text.Replace("\r\n", "\n");

        [SetUp]
        public void Setup()
        {
            // Verify that time and number separators are culture-independent
            Thread.CurrentThread.CurrentCulture = CultureInfo.GetCultureInfo("fi");
        }
    }
}
