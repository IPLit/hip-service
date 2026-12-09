namespace In.ProjectEKA.HipService.Logger
{
    using System;
    using System.Collections.Generic;
    using Serilog.Events;

    public static class Log
    {
        public static void Information(string format, params object[] arg)
        {
            Write(LogEventLevel.Information, null, format, arg);
        }

        public static void Warn(string format, params object[] arg)
        {
            Write(LogEventLevel.Warning, null, format, arg);
        }

        public static void Debug(string format, params object[] arg)
        {
            Write(LogEventLevel.Debug, null, format, arg);
        }

        public static void Error(string format, params object[] arg)
        {
            Write(LogEventLevel.Warning, null, format, arg);
        }

        public static void Error(Exception exception, string format, params object[] arg)
        {
            Write(LogEventLevel.Warning, exception, format, arg);
        }

        public static void Error(params object[] arg)
        {
            if (arg != null && arg.Length > 0 && arg[0] is Exception exception)
            {
                var detail = arg.Length > 1 ? arg[1] : exception.Message;
                Write(LogEventLevel.Warning, exception, LogTemplate.ExceptionTemplate, new object[] { detail });
                return;
            }

            Write(LogEventLevel.Warning, null, LogTemplate.ErrorTemplate, arg);
        }

        public static void Fatal(Exception exception, string format, params object[] arg)
        {
            Write(LogEventLevel.Error, exception, format, arg);
        }

        public static void Fatal(Exception exception, params object[] arg)
        {
            Write(LogEventLevel.Error, exception, LogTemplate.ExceptionTemplate, arg);
        }

        /// <summary>
        /// Binds template arguments as individual properties. Forwarding a params array
        /// straight into Serilog selects the generic single-value overload, so the array
        /// is stored as one value and named properties (and the exception) are dropped.
        /// </summary>
        private static void Write(LogEventLevel level, Exception exception, string messageTemplate, object[] propertyValues)
        {
            try
            {
                var logger = Serilog.Log.Logger;
                if (!logger.IsEnabled(level))
                    return;

                if (string.IsNullOrEmpty(messageTemplate))
                    messageTemplate = exception?.Message ?? LogTemplate.ErrorTemplate;

                if (!logger.BindMessageTemplate(
                        messageTemplate,
                        propertyValues ?? Array.Empty<object>(),
                        out var parsedTemplate,
                        out var boundProperties))
                {
                    WriteFallback(logger, level, exception, messageTemplate);
                    return;
                }

                var properties = new List<LogEventProperty>(boundProperties);
                if (level >= LogEventLevel.Warning)
                    properties.AddRange(ErrorSourceLocation.Capture());

                logger.Write(new LogEvent(DateTimeOffset.Now, level, exception, parsedTemplate, properties));
            }
            catch (Exception loggingFailure)
            {
                try
                {
                    WriteFallback(Serilog.Log.Logger, level, exception ?? loggingFailure, messageTemplate);
                }
                catch
                {
                    // Logging must not stop the request that is being processed.
                }
            }
        }

        private static void WriteFallback(Serilog.ILogger logger, LogEventLevel level, Exception exception, string message)
        {
            logger.Write(level, exception, "Error Occured {Error}", message ?? string.Empty);
        }
    }
}
