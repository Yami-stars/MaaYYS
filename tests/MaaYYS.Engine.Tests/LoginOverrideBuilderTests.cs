using System.Text.Json.Nodes;
using MaaYYS.Engine.Config;
using MaaYYS.Engine.Execution;
using Xunit;

namespace MaaYYS.Engine.Tests;

/// <summary>
/// 账号管理 → 「打开游戏」override 的编译规则。
/// 关键约束：没配置时不能留下空 <c>expected</c>（空正则会命中任意 OCR 结果），
/// 所以资源里的登录节点默认禁用，只有拿到非空值才启用。
/// </summary>
public sealed class LoginOverrideBuilderTests
{
    [Fact]
    public void 账户名与区服都配置时启用对应节点()
    {
        JsonObject? result = LoginOverrideBuilder.Build("主号", "晴空日和");

        Assert.NotNull(result);

        var account = (JsonObject)result![LoginOverrideBuilder.AccountListNode]!;
        Assert.True(account["enabled"]!.GetValue<bool>());
        Assert.Equal("^主号.*", account["expected"]!.GetValue<string>());

        var server = (JsonObject)result[LoginOverrideBuilder.ServerTargetNode]!;
        Assert.True(server["enabled"]!.GetValue<bool>());
        Assert.Equal(@"^晴\s*空\s*日\s*和\s*$", server["expected"]!.GetValue<string>());

        var serverList = (JsonObject)result[LoginOverrideBuilder.ServerListNode]!;
        Assert.Equal(@"^晴\s*空\s*日\s*和\s*", serverList["expected"]!.GetValue<string>());

        // 扫码页 / 下拉 / 进入游戏 / 切换按钮 都是纯启用
        foreach (string node in new[]
                 {
                     LoginOverrideBuilder.ScanPageNode,
                     LoginOverrideBuilder.AccountDropdownNode,
                     LoginOverrideBuilder.EnterGameNode,
                     LoginOverrideBuilder.ServerSwitchNode,
                 })
        {
            var item = (JsonObject)result[node]!;
            Assert.True(item["enabled"]!.GetValue<bool>());
        }
    }

    [Fact]
    public void 只配置账户名时不碰区服节点()
    {
        JsonObject? result = LoginOverrideBuilder.Build("主号", null);

        Assert.NotNull(result);
        Assert.NotNull(result![LoginOverrideBuilder.AccountListNode]);
        Assert.Null(result[LoginOverrideBuilder.ServerTargetNode]);
        Assert.Null(result[LoginOverrideBuilder.ServerSwitchNode]);
    }

    [Fact]
    public void 只配置区服时不碰账号节点()
    {
        JsonObject? result = LoginOverrideBuilder.Build(null, "晴空日和");

        Assert.NotNull(result);
        Assert.NotNull(result![LoginOverrideBuilder.ServerTargetNode]);
        Assert.Null(result[LoginOverrideBuilder.AccountListNode]);
        Assert.Null(result[LoginOverrideBuilder.ScanPageNode]);
    }

    [Fact]
    public void 都为空时返回null不改变现有行为()
    {
        Assert.Null(LoginOverrideBuilder.Build(null, null));
        Assert.Null(LoginOverrideBuilder.Build("  ", "  "));
    }

    [Fact]
    public void 账户名里的正则元字符按字面量转义()
    {
        JsonObject? result = LoginOverrideBuilder.Build("A+B(测试)", null);

        var account = (JsonObject)result![LoginOverrideBuilder.AccountListNode]!;
        Assert.Equal(@"^A\+B\(.*", account["expected"]!.GetValue<string>());
    }

    [Fact]
    public void ExecutionPlan把账号override合并进pipelineOverride()
    {
        string root = Path.Combine(Path.GetTempPath(), "maayys-login-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "pack"));
        try
        {
            File.WriteAllText(Path.Combine(root, "tasks.json"), """
            {
              "task": [ { "name": "打开游戏", "entry": "启动游戏", "option": ["失败重启"] } ],
              "option": {
                "失败重启": {
                  "type": "switch",
                  "default_case": "Yes",
                  "cases": [ { "name": "Yes", "pipeline_override": { "重启游戏": { "enabled": true } } } ]
                }
              }
            }
            """);
            File.WriteAllText(Path.Combine(root, "interface.json"), """
            {
              "interface_version": 2,
              "name": "login-test",
              "version": "v1.0.0",
              "controller": [ { "name": "Win32", "type": "Win32",
                "win32": { "window_regex": "阴阳师", "class_regex": "Win32Window" } } ],
              "resource": [ { "name": "官服", "path": ["./pack"] } ],
              "task": [],
              "import": [ "tasks.json" ]
            }
            """);

            List<string> errors = [];
            InterfaceConfig config = InterfaceConfig.Load(Path.Combine(root, "interface.json"), errors);

            var extra = new Dictionary<string, JsonObject>(StringComparer.Ordinal)
            {
                ["打开游戏"] = LoginOverrideBuilder.Build("主号", "晴空日和")!,
            };

            ExecutionItem item = ExecutionPlan.BuildItem(
                config,
                new TaskSelection { Name = "打开游戏" },
                null,
                extra);

            Assert.Equal("启动游戏", item.Entry);
            Assert.NotNull(item.PipelineOverride);

            JsonNode overrideNode = JsonNode.Parse(item.PipelineOverride!)!;
            Assert.True(overrideNode["重启游戏"]!["enabled"]!.GetValue<bool>());
            Assert.Equal("^主号.*", overrideNode[LoginOverrideBuilder.AccountListNode]!["expected"]!.GetValue<string>());
            Assert.Equal(@"^晴\s*空\s*日\s*和\s*$", overrideNode[LoginOverrideBuilder.ServerTargetNode]!["expected"]!.GetValue<string>());
        }
        finally
        {
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (IOException)
            {
                // 临时目录清不掉不影响结论
            }
        }
    }


    [Fact]
    public void B站区服模式容忍OCR的空格与连字符差异()
    {
        JsonObject? result = LoginOverrideBuilder.Build(null, "B站-情意相投");
        Assert.NotNull(result);

        string target = result![LoginOverrideBuilder.ServerTargetNode]!["expected"]!.GetValue<string>();
        string list = result[LoginOverrideBuilder.ServerListNode]!["expected"]!.GetValue<string>();

        // 实测区服页 OCR 读成 "B站-情意相投"，列表里偶发空格/破折号/误认成「一」
        foreach (string ocr in new[] { "B站-情意相投", "B 站—情意相投", "B站一情意相投", "B站 情意相投" })
        {
            Assert.Matches(target, ocr);
            Assert.Matches(list, ocr);
        }

        Assert.DoesNotMatch(target, "B站-亲密无间");
    }
}
