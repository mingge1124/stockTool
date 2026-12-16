# 行情小窗 · stockTool

一个常驻 Windows 系统托盘的行情工具。左键点击「速览」图标，黑色毛玻璃小窗会列出自选股的缩写和价格。点击别处或按 Esc 即可收起。程序每 10 秒向腾讯行情请求一次报价。

## 从源码编译 EXE

以下命令适用于装有 .NET Framework 4.8 的 64 位 Windows。编译器和 WPF 组件随 .NET Framework 提供，无需安装 Visual Studio 或下载 NuGet 包。

1. [下载源码 ZIP](https://github.com/mingge1124/stockTool/archive/refs/heads/main.zip) 并解压，或运行 `git clone https://github.com/mingge1124/stockTool.git`。
2. 进入同时包含 `Widget.cs` 和 `Quotes.cs` 的目录，在资源管理器地址栏输入 `powershell` 并回车。
3. 复制下面整段命令，在 PowerShell 中运行。

```powershell
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$references = @(
    "/r:$framework\WPF\PresentationFramework.dll"
    "/r:$framework\WPF\PresentationCore.dll"
    "/r:$framework\WPF\WindowsBase.dll"
    "/r:System.Windows.Forms.dll"
    "/r:System.Drawing.dll"
    "/r:System.Xaml.dll"
    "/r:System.Net.Http.dll"
    "/r:System.Xml.Linq.dll"
)

& "$framework\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 /out:行情小窗.exe @references Widget.cs Quotes.cs
if ($LASTEXITCODE -ne 0) { throw "编译失败，请检查上面的错误信息。" }
Get-Item -LiteralPath .\行情小窗.exe
```

编译成功后，双击当前目录中的 **行情小窗.exe**。也可以将这个 EXE 单独复制到具备上述运行环境的电脑上。重新编译前，请先右键托盘图标选择「退出」，以便覆盖原文件。

## 查看行情

启动后，在任务栏右下角找名为 **速览** 的灰色圆形图标。若图标被折叠，点 **∧** 展开隐藏图标。程序只运行一个实例，重复双击 EXE 时请直接查看托盘。

| 操作 | 效果 |
| --- | --- |
| 左键点击图标 | 展开或收起行情面板 |
| 鼠标悬停在价格上 | 查看行情源返回的报价时间 |
| 右键 → 管理自选… | 添加、删除、排序或修改缩写 |
| 右键 → 显示涨跌幅 | 切换价格右侧的涨跌幅，默认关闭。数字 `+1.23` 表示上涨 1.23% |
| 右键 → 退出 | 关闭程序并停止刷新 |

刷新频率与报价时间可能不同。休市或行情延迟时，请以悬停显示的时间为准。请求失败时，上一笔报价会变淡，程序会在下一轮重试。缺少有效报价时显示 `—`。

## 设置自选股

首次启动默认显示 `GZMT`。打开「管理自选…」，每行填写一个代码，程序会自动查询拼音首字母。也可以在代码后加一个空格，再填写自己的缩写。下面的内容可以直接粘贴到编辑框。

```text
600519
sz000001 PAYH
sh000001 SZZS
hk00700 TX
AAPL AAPL
```

- 沪深股票可填六位代码，港股可填五位代码，美股可填交易代码。遇到同号证券请写明市场，例如 `000001` 默认按深市处理，上证指数需填 `sh000001`。
- 自定义缩写以英文字母开头，支持 1 至 24 个英文字母或数字，保存时自动转为大写。若自动查询不到首字母，可手动填写缩写。
- 调整行序即可改变显示顺序。删除整行即可移除该证券。至少保留一行，代码不能重复。点击「保存」时需要联网校验。

自选列表和涨跌幅开关保存在 `%LOCALAPPDATA%\行情小窗\settings.xml`。迁移到另一台电脑时，可先退出程序，再将该文件复制到目标电脑的同一位置。
