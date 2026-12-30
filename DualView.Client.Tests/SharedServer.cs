using DualView.Client.Tests.Fixtures;

namespace DualView.Client.Tests;

/// <summary>
///   Starts the server that most tests use
/// </summary>
[SetUpFixture]
public class SharedServer
{
    public static TestServer Instance { get; private set; } = null!;
    public static SharedData Data { get; private set; } = null!;

    [OneTimeSetUp]
    public async Task Start()
    {
        Instance = await TestServer.StartNewAsync();
        Data = await SharedData.CreateAsync(Instance);
    }

    [OneTimeTearDown]
    public async Task Stop()
    {
        // May be missing if the starting failed
        if (Instance != null!)
            await Instance.DisposeAsync();
    }
}
