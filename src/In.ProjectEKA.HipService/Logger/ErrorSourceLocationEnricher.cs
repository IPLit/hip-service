namespace In.ProjectEKA.HipService.Logger
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using Serilog.Core;
    using Serilog.Events;

    /// <summary>
    /// Adds source file and line only for Error and Fatal events.
    /// Information and Debug never walk the stack.
    /// </summary>
    public sealed class ErrorSourceLocationEnricher : ILogEventEnricher
    {
        public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
        {
            if (logEvent == null || logEvent.Level < LogEventLevel.Error)
                return;

            if (logEvent.Properties.ContainsKey(ErrorSourceLocation.FileProperty))
                return;

            foreach (var property in ErrorSourceLocation.Capture())
                logEvent.AddPropertyIfAbsent(property);
        }
    }

    public static class ErrorSourceLocation
    {
        public const string FileProperty = "SourceFile";
        public const string LineProperty = "SourceLine";

        public static LogEventProperty[] Capture()
        {
            var frame = FindApplicationFrame();
            if (frame == null)
                return Array.Empty<LogEventProperty>();

            var file = frame.GetFileName();
            var line = frame.GetFileLineNumber();
            if (string.IsNullOrEmpty(file) || line <= 0)
                return Array.Empty<LogEventProperty>();

            return new[]
            {
                new LogEventProperty(FileProperty, new ScalarValue(Path.GetFileName(file))),
                new LogEventProperty(LineProperty, new ScalarValue(line))
            };
        }

        private static StackFrame FindApplicationFrame()
        {
            var frames = new StackTrace(true).GetFrames();
            if (frames == null)
                return null;

            foreach (var frame in frames)
            {
                var typeName = frame.GetMethod()?.DeclaringType?.FullName;
                if (string.IsNullOrEmpty(typeName))
                    continue;

                if (typeName.StartsWith("System.", StringComparison.Ordinal)
                    || typeName.StartsWith("Serilog", StringComparison.Ordinal)
                    || typeName.StartsWith("Microsoft.", StringComparison.Ordinal)
                    || typeName.StartsWith("In.ProjectEKA.HipService.Logger", StringComparison.Ordinal))
                    continue;

                if (frame.GetFileLineNumber() <= 0)
                    continue;

                return frame;
            }

            return null;
        }
    }
}
