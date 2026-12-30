using DualView.Server.Utilities;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DualView.Server.Tests;

public class ReportInvalidRequestsTests
{
    public static TheoryData<Exception, int?> Exceptions => new()
    {
        { new ArgumentException("Tag not found"), StatusCodes.Status400BadRequest },
        { new InvalidOperationException("Name is taken"), StatusCodes.Status409Conflict },
        { new ArgumentNullException("item"), null },
        { new ArgumentOutOfRangeException("index"), null },
        { new ObjectDisposedException("context"), null },
        { new Exception("Other"), null },
    };

    [Theory]
    [MemberData(nameof(Exceptions), DisableDiscoveryEnumeration = true)]
    public void OnException_ReportsAndLogsOnlyInvalidRequests(Exception exception, int? expectedStatus)
    {
        var log = new ListLoggerProvider();
        using var services = new ServiceCollection().AddLogging(l => l.AddProvider(log)).BuildServiceProvider();
        var action = new ActionContext(new DefaultHttpContext { RequestServices = services }, new RouteData(),
            new ActionDescriptor());
        var context = new ExceptionContext(action, []) { Exception = exception };

        new ReportInvalidRequestsAttribute().OnException(context);

        if (expectedStatus == null)
        {
            // The server's general error handling logs these
            Assert.Null(context.Result);
            return;
        }

        var result = Assert.IsAssignableFrom<ObjectResult>(context.Result);
        Assert.Equal(expectedStatus, result.StatusCode);
        Assert.Equal(exception.Message, result.Value);
        Assert.Equal([exception], log.Exceptions);
    }

    private sealed class ListLoggerProvider : ILoggerProvider, ILogger
    {
        public List<Exception?> Exceptions { get; } = [];

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Exceptions.Add(exception);
        }

        public void Dispose()
        {
        }
    }
}
