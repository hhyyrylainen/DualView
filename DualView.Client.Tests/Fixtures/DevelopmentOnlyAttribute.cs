using NUnit.Framework.Interfaces;
using NUnit.Framework.Internal;

namespace DualView.Client.Tests.Fixtures;

/// <summary>
///   Skips tests that need the development pages when testing a published server
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class DevelopmentOnlyAttribute : NUnitAttribute, IApplyToTest
{
    public void ApplyToTest(Test test)
    {
        if (!TestServer.IsPublished || test.RunState == RunState.NotRunnable)
            return;

        test.RunState = RunState.Ignored;
        test.Properties.Set(PropertyNames.SkipReason, "Needs pages that are only in development builds");
    }
}
