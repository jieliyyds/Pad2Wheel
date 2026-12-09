using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace G7Probe
{
    internal sealed class Report : IDisposable
    {
        private readonly StreamWriter writer;
        internal Report(string path)
        {
            if (path == null) return;
            writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(true));
            writer.AutoFlush = true;
        }
        internal void Line(string template, params object[] values)
        {
            if (writer != null) writer.WriteLine(string.Format(CultureInfo.InvariantCulture, template, values));
        }
        public void Dispose() { if (writer != null) writer.Dispose(); }
    }
}


