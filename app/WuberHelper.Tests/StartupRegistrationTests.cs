using WuberHelper.Core;
using Xunit;

namespace WuberHelper.Tests;

public sealed class StartupRegistrationTests
{
    private sealed class FakeMsixStartup : IStartupRegistry
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) { }
    }

    private sealed class FakeRegistryStartup : IStartupRegistry
    {
        public bool IsEnabled() => false;
        public void SetEnabled(bool enabled) { }
    }

    [Fact]
    public void Create_WhenPackaged_ReturnsMsixStartup()
    {
        IStartupRegistry created = StartupRegistration.Create(
            isPackaged: () => true,
            createMsix: () => new FakeMsixStartup(),
            createRegistry: () => new FakeRegistryStartup());

        Assert.IsType<FakeMsixStartup>(created);
    }

    [Fact]
    public void Create_WhenUnpackaged_ReturnsRegistryStartup()
    {
        IStartupRegistry created = StartupRegistration.Create(
            isPackaged: () => false,
            createMsix: () => new FakeMsixStartup(),
            createRegistry: () => new FakeRegistryStartup());

        Assert.IsType<FakeRegistryStartup>(created);
    }
}
