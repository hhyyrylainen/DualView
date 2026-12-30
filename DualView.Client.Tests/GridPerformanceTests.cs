using System.Diagnostics;
using DualView.Client.Tests.Fixtures;

namespace DualView.Client.Tests;

/// <summary>
///   Checks that the largest page size of the desktop app is usable. The limits are loose as the speed depends on the
///   computer, the exact times are printed.
/// </summary>
[TestFixture]
[DevelopmentOnly]
public class GridPerformanceTests : WebTestBase
{
    private const string WaitForPaint =
        "() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(done)))";

    [Test]
    public async Task TwoThousandItems()
    {
        var timer = Stopwatch.StartNew();
        await OpenAsync($"/development/components?collection={Shared.Large.Id}&count=100");
        var items = Page.Locator("[aria-label=First] > .media-item");
        await Expect(items).ToHaveCountAsync(100);
        Report("Start with 100 items", timer);

        timer.Restart();
        await Page.GotoAsync($"/development/components?collection={Shared.Large.Id}&count=2000");
        await Expect(items).ToHaveCountAsync(2000, new() { Timeout = 30000 });
        Report("Start with 2000 items", timer);

        // Measured inside the browser to not include the time taken by the test framework
        async Task<double> MeasureAsync(string name, string action, string condition)
        {
            var time = await Page.EvaluateAsync<double>($$"""
                async () => {
                    const start = performance.now();
                    {{action}}
                    while (!({{condition}}))
                        await new Promise(requestAnimationFrame);

                    await ({{WaitForPaint}})();
                    return performance.now() - start;
                }
                """);
            await TestContext.Out.WriteLineAsync($"{name}: {time:0} ms");
            return time;
        }

        const string grid = "document.querySelector('[aria-label=First]')";
        const string selected = grid + ".querySelectorAll('.selected').length";

        var first = await MeasureAsync("First selection", $"{grid}.children[5].firstElementChild.click();",
            $"{selected} === 1");
        var second = await MeasureAsync("Second selection", $"{grid}.children[6].firstElementChild.click();",
            $"{selected} === 2");
        var all = await MeasureAsync("Select all",
            "[...document.querySelectorAll('button')].find(b => b.textContent === 'Select all').click();",
            $"{selected} === 2000");
        await MeasureAsync("Deselect all",
            "[...document.querySelectorAll('button')].find(b => b.textContent === 'Deselect all').click();",
            $"{selected} === 0");

        var scrolling = await Page.EvaluateAsync<double[]>($$"""
            async () => {
                const grid = {{grid}};
                const times = [];
                let last = performance.now();
                for (let i = 0; i < 120; ++i) {
                    grid.scrollTop += 300;
                    await new Promise(requestAnimationFrame);
                    const now = performance.now();
                    times.push(now - last);
                    last = now;
                }
                return times;
            }
            """);
        await TestContext.Out.WriteLineAsync(
            $"Scrolling frames: average {scrolling.Average():0} ms, worst {scrolling.Max():0} ms");

        Assert.Multiple(() =>
        {
            Assert.That(Math.Min(first, second), Is.LessThan(500));
            Assert.That(all, Is.LessThan(1500));
            Assert.That(scrolling.Average(), Is.LessThan(60));
        });
    }

    private static void Report(string name, Stopwatch timer)
    {
        TestContext.Out.WriteLine($"{name}: {timer.ElapsedMilliseconds} ms");
    }
}
