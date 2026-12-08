using System;
using System.Collections.Generic;
using HipLog = In.ProjectEKA.HipService.Logger.Log;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Xunit;

namespace In.ProjectEKA.HipServiceTest.Logger
{
    public class LogTest
    {
        [Fact]
        public void ErrorBindsExceptionAndNamedProperties()
        {
            var sink = new CollectingSink();
            var previous = Serilog.Log.Logger;
            var testLogger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
            Serilog.Log.Logger = testLogger;
            try
            {
                var exception = new InvalidOperationException("token missing");
                HipLog.Error(exception,
                    "Error happened for notification-care context request for patient {PatientReferenceNumber} and care context {CareContextReference}",
                    "GAN204041",
                    "visit-1");

                var logEvent = Assert.Single(sink.Events);
                Assert.Same(exception, logEvent.Exception);
                Assert.Equal("GAN204041", Scalar(logEvent, "PatientReferenceNumber"));
                Assert.Equal("visit-1", Scalar(logEvent, "CareContextReference"));
                Assert.Equal("LogTest.cs", Scalar(logEvent, "SourceFile"));
                var line = Assert.IsType<ScalarValue>(logEvent.Properties["SourceLine"]);
                Assert.True(Assert.IsType<int>(line.Value) > 0);
            }
            finally
            {
                Serilog.Log.Logger = previous;
                testLogger.Dispose();
            }
        }

        [Fact]
        public void InformationDoesNotCaptureSourceLocation()
        {
            var sink = new CollectingSink();
            var previous = Serilog.Log.Logger;
            var testLogger = new LoggerConfiguration().MinimumLevel.Verbose().WriteTo.Sink(sink).CreateLogger();
            Serilog.Log.Logger = testLogger;
            try
            {
                HipLog.Information("Request {RequestId} received.", "req-1");

                var logEvent = Assert.Single(sink.Events);
                Assert.False(logEvent.Properties.ContainsKey("SourceFile"));
                Assert.False(logEvent.Properties.ContainsKey("SourceLine"));
            }
            finally
            {
                Serilog.Log.Logger = previous;
                testLogger.Dispose();
            }
        }

        private static string Scalar(LogEvent logEvent, string name)
        {
            Assert.True(logEvent.Properties.TryGetValue(name, out var value));
            var scalar = Assert.IsType<ScalarValue>(value);
            return Assert.IsType<string>(scalar.Value);
        }

        private sealed class CollectingSink : ILogEventSink
        {
            public List<LogEvent> Events { get; } = new List<LogEvent>();

            public void Emit(LogEvent logEvent)
            {
                Events.Add(logEvent);
            }
        }
    }
}
