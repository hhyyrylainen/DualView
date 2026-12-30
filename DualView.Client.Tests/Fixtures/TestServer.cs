using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using DualView.Client.ProxyServices;
using DualView.Shared.Services;

namespace DualView.Client.Tests.Fixtures;

/// <summary>
///   A real server running as a separate process with a temporary data folder. Never uses the real data folder or the
///   normal port.
/// </summary>
/// <remarks>
///   <para>
///     Set the environment variable DUALVIEW_TEST_SERVER to the path of a published DualView.Server executable to test
///     that instead of the development build.
///   </para>
/// </remarks>
public sealed class TestServer : IAsyncDisposable
{
    private const string PublishedServerVariable = "DUALVIEW_TEST_SERVER";

    // Below the ports that the operating system uses for outgoing connections, and doesn't include the normal port
    private const int FirstPort = 20000;
    private const int LastPort = 30000;

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);

    private readonly string baseFolder;
    private readonly FileStream portReservation;
    private readonly ConcurrentQueue<string> output = new();

    private Process? process;

    private TestServer(string baseFolder, int port, FileStream portReservation)
    {
        this.baseFolder = baseFolder;
        this.portReservation = portReservation;

        // A different name than the one used with the browser makes sure that nothing depends on it
        BaseUrl = $"http://localhost:{port}";
        HttpClient = new HttpClient { BaseAddress = new Uri(BaseUrl) };
        Database = new WebDatabaseProxy(HttpClient);
        API = new WebAPIProxy(HttpClient);
        Data = new TestData(this);
    }

    /// <summary>
    ///   True when testing a published server instead of the development build
    /// </summary>
    public static bool IsPublished =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(PublishedServerVariable));

    public string BaseUrl { get; }

    /// <summary>
    ///   Data folder of the server
    /// </summary>
    public string DataFolder => Path.Join(baseFolder, "data", "DualView");

    /// <summary>
    ///   A client that has access due to being on the same computer. Use <see cref="CreateRemoteClient"/> for one that
    ///   doesn't.
    /// </summary>
    public HttpClient HttpClient { get; }

    public IClientDatabaseService Database { get; }
    public IBackendAPI API { get; }

    /// <summary>
    ///   Helpers for creating things on the server
    /// </summary>
    public TestData Data { get; }

    /// <param name="configuration">Extra lines for server-config.yaml</param>
    public static async Task<TestServer> StartNewAsync(string configuration = "")
    {
        var (port, portReservation) = ReservePort();
        var server = new TestServer(Directory.CreateTempSubdirectory("dualview-test-").FullName, port,
            portReservation);

        // This must exist, otherwise .NET ignores the environment variable
        Directory.CreateDirectory(server.DataFolder);
        server.WriteConfiguration(configuration);

        try
        {
            await server.StartAsync();
        }
        catch (Exception)
        {
            await server.DisposeAsync();
            throw;
        }

        return server;
    }

    /// <summary>
    ///   Changes the server configuration, which has an effect after a restart
    /// </summary>
    public void WriteConfiguration(string configuration)
    {
        File.WriteAllText(Path.Join(DataFolder, "server-config.yaml"), $"ListenUrl: {BaseUrl}\n{configuration}\n");
    }

    public async Task StartAsync()
    {
        if (process != null)
            throw new InvalidOperationException("Already running");

        var startInfo = CreateStartInfo();
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.Environment["XDG_DATA_HOME"] = Path.Join(baseFolder, "data");
        startInfo.Environment["ASPNETCORE_URLS"] = BaseUrl;

        process = Process.Start(startInfo) ?? throw new Exception("Failed to start the server");
        process.OutputDataReceived += (_, e) => StoreOutput(e.Data);
        process.ErrorDataReceived += (_, e) => StoreOutput(e.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        var timer = Stopwatch.StartNew();
        while (true)
        {
            if (process.HasExited)
                throw new Exception($"The server stopped with code {process.ExitCode}:\n{GetOutput()}");

            if (timer.Elapsed > StartTimeout)
                throw new Exception($"The server didn't start in time:\n{GetOutput()}");

            try
            {
                using var response = await HttpClient.GetAsync("api/v1/Auth/status");
                if (response.IsSuccessStatusCode)
                    break;
            }
            catch (HttpRequestException)
            {
                // Not started yet
            }

            await Task.Delay(100);
        }

        if (!File.Exists(Path.Join(DataFolder, "dualview-3.sqlite")))
        {
            await StopAsync();
            throw new Exception("The server is not using the temporary data folder");
        }
    }

    /// <summary>
    ///   Stops the server normally, the data is kept
    /// </summary>
    public async Task StopAsync()
    {
        if (process == null)
            return;

        if (!process.HasExited)
        {
            // Allow normal shutdown actions
            using var kill = Process.Start("kill", ["-TERM", process.Id.ToString()]);
            await kill.WaitForExitAsync();

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill(true);
                await process.WaitForExitAsync();
            }
        }

        process.Dispose();
        process = null;
    }

    public async Task RestartAsync()
    {
        await StopAsync();
        await StartAsync();
    }

    /// <summary>
    ///   Creates a client that looks like it is on another device, due to having a header added by reverse proxies. The
    ///   client stores cookies.
    /// </summary>
    public HttpClient CreateRemoteClient()
    {
        var client = new HttpClient(new HttpClientHandler { CookieContainer = new CookieContainer() })
        {
            BaseAddress = new Uri(BaseUrl),
        };
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "192.0.2.1");
        return client;
    }

    /// <summary>
    ///   Gets the latest output of the server
    /// </summary>
    public string GetOutput()
    {
        return string.Join('\n', output);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        HttpClient.Dispose();
        await portReservation.DisposeAsync();
        Directory.Delete(baseFolder, true);
    }

    /// <summary>
    ///   Finds a free port, and keeps it reserved with a locked file. Without that, test processes running at the same
    ///   time could select the same port and end up using the same server.
    /// </summary>
    private static (int Port, FileStream Reservation) ReservePort()
    {
        var folder = Directory.CreateDirectory(Path.Join(Path.GetTempPath(), "dualview-test-ports")).FullName;

        while (true)
        {
            var port = Random.Shared.Next(FirstPort, LastPort);
            FileStream reservation;

            try
            {
                reservation = new FileStream(Path.Join(folder, port.ToString()), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                // Used by another test
                continue;
            }

            try
            {
                using var listener = new TcpListener(IPAddress.Loopback, port);
                listener.Start();
                return (port, reservation);
            }
            catch (SocketException)
            {
                // Used by some other program
                reservation.Dispose();
            }
        }
    }

    private static ProcessStartInfo CreateStartInfo()
    {
        if (Environment.GetEnvironmentVariable(PublishedServerVariable) is { Length: > 0 } published)
        {
            return new ProcessStartInfo(published)
            {
                WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(published)),
                Environment = { ["ASPNETCORE_ENVIRONMENT"] = "Production" },
            };
        }

        // The configuration and framework folders are the same as for this
        var outputFolder = new DirectoryInfo(AppContext.BaseDirectory);
        var framework = outputFolder.Name;
        var configuration = outputFolder.Parent!.Name;
        var projectFolder = Path.Join(FindSolutionFolder(outputFolder), "DualView.Server");

        return new ProcessStartInfo("dotnet",
            [Path.Join(projectFolder, "bin", configuration, framework, "DualView.Server.dll")])
        {
            WorkingDirectory = projectFolder,
            Environment = { ["ASPNETCORE_ENVIRONMENT"] = "Development" },
        };
    }

    private static string FindSolutionFolder(DirectoryInfo? folder)
    {
        while (folder != null && !File.Exists(Path.Join(folder.FullName, "DualView.sln")))
            folder = folder.Parent;

        return folder?.FullName ?? throw new Exception("Solution folder not found");
    }

    private void StoreOutput(string? line)
    {
        if (line == null)
            return;

        output.Enqueue(line);
        while (output.Count > 200)
            output.TryDequeue(out _);
    }
}
