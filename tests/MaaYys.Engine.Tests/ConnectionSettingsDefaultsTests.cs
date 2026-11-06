using MaaYys.Engine.Config;
using Xunit;

namespace MaaYys.Engine.Tests;

/// <summary>F1：客户端类型 / 连接配置落到实例定义上的规则（含官服收敛）。</summary>
public sealed class ConnectionSettingsDefaultsTests
{
    private const string Official = "官服(雷电,mumu下载的选这个)";

    private static ResourceConfig Res(string name, string? label = null)
        => new() { Name = name, Label = label };

    private static List<ResourceConfig> RealResources() =>
    [
        Res(Official, "官服"),
        Res("官服2", "官服2(mumu和雷电下载的不要选这个,选第二个)"),
        Res("bilibili服", "B站服"),
    ];

    [Fact]
    public void PickOfficialClient_只认精确的官服标签()
    {
        List<ResourceConfig> resources =
        [
            Res("官服2", "官服2(...)"),
            Res(Official, "官服"),
            Res("bilibili服", "B站服"),
        ];

        Assert.Equal(Official, ConnectionSettingsDefaults.PickOfficialClient(resources)?.Name);
    }

    [Fact]
    public void PickOfficialClient_没有官服时回落第一条_空清单返回null()
    {
        Assert.Equal("first", ConnectionSettingsDefaults.PickOfficialClient([Res("first", "甲"), Res("second", "乙")])?.Name);
        Assert.Null(ConnectionSettingsDefaults.PickOfficialClient([]));
        Assert.Null(ConnectionSettingsDefaults.PickOfficialClient(null));
    }

    [Theory]
    [InlineData("Win32", InstanceDeviceKind.Win32)]
    [InlineData("win32", InstanceDeviceKind.Win32)]
    [InlineData("桌面版", InstanceDeviceKind.Win32)]
    [InlineData("Android", InstanceDeviceKind.Adb)]
    [InlineData("adb", InstanceDeviceKind.Adb)]
    public void ResolveDeviceKind_映射Windows支持的控制器(string name, InstanceDeviceKind expected)
        => Assert.Equal(expected, ConnectionSettingsDefaults.ResolveDeviceKind(name)!.Value);

    [Theory]
    [InlineData("PlayCover")]
    [InlineData("")]
    [InlineData(null)]
    public void ResolveDeviceKind_不支持的控制器返回null(string? name)
        => Assert.Null(ConnectionSettingsDefaults.ResolveDeviceKind(name));

    [Fact]
    public void ResolveClientType_保存值合法时原样返回()
    {
        var settings = new ConnectionSettings { ClientType = "bilibili服" };
        Assert.Equal("bilibili服", ConnectionSettingsDefaults.ResolveClientType(settings, RealResources(), _ => true));
    }

    [Fact]
    public void ResolveClientType_被收敛规则挡住时回落官服()
    {
        var settings = new ConnectionSettings { ClientType = "bilibili服" };
        string result = ConnectionSettingsDefaults.ResolveClientType(
            settings,
            RealResources(),
            name => string.Equals(name, Official, StringComparison.Ordinal));

        Assert.Equal(Official, result);
    }

    [Fact]
    public void ResolveClientType_空配置回落官服_资源不可用时返回空串()
    {
        Assert.Equal(Official, ConnectionSettingsDefaults.ResolveClientType(new ConnectionSettings(), RealResources(), _ => true));
        Assert.Equal(string.Empty, ConnectionSettingsDefaults.ResolveClientType(
            new ConnectionSettings { ClientType = "已失效" }, [], _ => false));
    }

    [Fact]
    public void ApplySelection_合法选择写入定义并返回改动字段()
    {
        var definition = new InstanceDefinition { ResourceName = "base", DeviceKind = InstanceDeviceKind.Adb };

        IReadOnlyList<string> changed = ConnectionSettingsDefaults.ApplySelection(
            definition, Official, "Win32", _ => true);

        Assert.Equal(Official, definition.ResourceName);
        Assert.Equal(InstanceDeviceKind.Win32, definition.DeviceKind);
        Assert.Contains(nameof(InstanceDefinition.ResourceName), changed);
        Assert.Contains(nameof(InstanceDefinition.DeviceKind), changed);
        Assert.NotEqual(default, definition.UpdatedAt);
    }

    [Fact]
    public void ApplySelection_非法资源名与不支持的控制器不写入()
    {
        var definition = new InstanceDefinition { ResourceName = "base", DeviceKind = InstanceDeviceKind.Win32 };

        IReadOnlyList<string> changed = ConnectionSettingsDefaults.ApplySelection(
            definition, "不存在的资源集", "PlayCover", _ => false);

        Assert.Equal("base", definition.ResourceName);
        Assert.Equal(InstanceDeviceKind.Win32, definition.DeviceKind);
        Assert.Empty(changed);
    }

    [Fact]
    public void ApplySelection_只改一项时另一项保持原值()
    {
        var definition = new InstanceDefinition { ResourceName = "base", DeviceKind = InstanceDeviceKind.Adb };

        IReadOnlyList<string> changed = ConnectionSettingsDefaults.ApplySelection(definition, clientType: Official);

        Assert.Equal(Official, definition.ResourceName);
        Assert.Equal(InstanceDeviceKind.Adb, definition.DeviceKind);
        Assert.Equal([nameof(InstanceDefinition.ResourceName)], changed);
    }

    [Fact]
    public void ApplyNewInstanceDefaults_把全局设置写进新建实例()
    {
        var settings = new ConnectionSettings
        {
            ClientType = Official,
            ConnectionPreset = "Android",
            ScreencapMethod = "PrintWindow",
            InputMethod = "PostMessage",
            PreviewFps = 12,
            Win32TitleRegex = "阴阳师-测试",
        };
        var definition = new InstanceDefinition();

        ConnectionSettingsDefaults.ApplyNewInstanceDefaults(definition, settings, Official, _ => true);

        Assert.Equal(Official, definition.ResourceName);
        Assert.Equal(InstanceDeviceKind.Adb, definition.DeviceKind);
        Assert.Equal("PrintWindow", definition.ScreencapMethod);
        Assert.Equal("PostMessage", definition.InputMethod);
        Assert.Equal(12, definition.PreviewFps);
        Assert.Equal("阴阳师-测试", definition.Win32TitleRegex);
    }
}
