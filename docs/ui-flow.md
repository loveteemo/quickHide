# quickHide 代码导览与界面性能回归

## 主流程

- `Program.cs`：数据目录、单实例和启动入口。`TrayContext.cs` 管理消息循环、托盘、热键、配置重载与主页实例；`HotkeyWindow.cs` 接收系统热键。
- `HomeForm.cs`：导航与状态栏。首次 `ShowHome` 创建主页和进程页；首个 `Application.Idle` 预建设置页与控件句柄。用户抢先点击时也走 `EnsureSettings`，只建一次。点关闭默认隐藏，重新打开复用实例并请求刷新列表。
- `ProcessPanel.cs`：根据列表模式发起扫描，后台收集数据，UI 线程根据 `scanSeq` 丢弃过期结果并更新列表。进程勾选写入内存配置，窗口勾选由窗口选择集合跟踪。
- `SettingsPanel.cs`：`ShowProcessRules` 将配置显示到 `ProcessTagsEditor`，`ReadProcessRules` 反向同步。回填由 `loading` 抑制保存；修改经 700 ms 防抖写盘，`TrayContext.ApplyReload` 应用变更。热键录入期间暂停注册，失焦或关窗提交。
- `HideEngine.cs` 处理窗口状态和还原；`AudioMuter.cs`、`MemoryCleaner.cs`、`Autorun.cs` 分别负责音频、内存和开机自启。UI 不直接实现这些系统操作。

## 渲染边界

`Theme.cs` 采用预合成颜色与自绘圆角，不是逐帧做背景模糊。设置页由自适应表单嵌套六张 `CardTable`；构造和显隐时要批量布局，否则每行的变化都可能让父表重新测量。不要在切页事件里同步强刷整棵控件树。`OverlayScrollBar.cs` 根据原生滚动状态同步滑块，保留滚轮和键盘行为。

## 在项目根目录运行（PowerShell）

```powershell
$csc = "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$out = Join-Path $env:TEMP 'QuickHide-UiTiming.exe'
& $csc /nologo /optimize /main:UiTiming /r:System.Web.Extensions.dll "/out:$out" src\*.cs tests\UiTiming.cs
if ($LASTEXITCODE -eq 0) { & $out }
.\tests\run-tests.ps1
```

`UiTiming` 在屏幕外运行真实 WinForms 控件，用临时配置跳过真实托盘与计划任务读取。`show_ms` 为构造到 `Show/Update` 返回，`settled_ms` 含一次空闲预热，非所有后台扫描完成时间。首次设置单独看，后十次取中位数；`click` 为同步点击耗时，`layouts` 为卡片布局次数。重开只测窗体隐藏/显示，不含托盘事件与主动刷新。不要将离屏结果等同于显示器实际出帧耗时。

发布前在真实桌面检查：刚启动立即点设置、连续切页、拖动滚动条到最后一项、切换缩放比例、从两个页面分别关闭再从托盘打开，确认无闪白、截断或热键录入状态残留。
