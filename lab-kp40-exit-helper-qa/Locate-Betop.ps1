& {
    $names = @('betopgame','aipan70','betopfirmwareext','bootcommander','pad2wheel','g7pro','g7pro.motion')
    function Get-Blockers { @(Get-Process -ErrorAction Stop | Where-Object { $names -contains $_.ProcessName }) }
    function Show-Blockers($items) {
        if (@($items).Count -eq 0) { Write-Host '北通及 Pad2Wheel 相关进程已全部退出。' -ForegroundColor Green; return }
        Write-Host '仍在运行（仅显示类别，不输出路径或PID）：'
        $items | Group-Object ProcessName | ForEach-Object { Write-Host ('  {0}: {1}' -f $_.Name,$_.Count) }
    }
    try { $block = @(Get-Blockers) } catch { Write-Host '无法完整枚举进程，停止；不进行任何关闭操作。'; return }
    Show-Blockers $block
    if ($block.Count -eq 0) { Write-Host '现在可以直接运行原来的北通 mini v2。'; return }
    if (@($block | Where-Object { $_.ProcessName -in @('betopfirmwareext','bootcommander') }).Count) {
        Write-Host '发现固件/启动辅助进程。不要关闭、不要拔设备或重启，请等待官方流程正常完成。' -ForegroundColor Yellow; return
    }
    if (-not ('BetopSafeWindow20261225' -as [type])) {
        try { Add-Type -ErrorAction Stop -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class BetopSafeWindow20261225 {
    private delegate bool Walker(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Walker f, IntPtr p);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint id);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder b, int n);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder b, int n);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint rights, bool inherit, uint id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr h, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h,uint flags,StringBuilder p,ref uint size);
    private static bool Matches(IntPtr h, uint id) {
        uint owner;
        if (!IsWindow(h) || GetAncestor(h,2)!=h || GetWindow(h,4)!=IntPtr.Zero || GetWindowThreadProcessId(h,out owner)==0 || owner!=id) return false;
        StringBuilder title=new StringBuilder(80), cls=new StringBuilder(80);
        return GetWindowText(h,title,title.Capacity)>0 && GetClassName(h,cls,cls.Capacity)>0 && String.Equals(title.ToString(),"BetopGameMain",StringComparison.OrdinalIgnoreCase) && (cls.ToString()=="Chrome_WidgetWin_1" || cls.ToString()=="Chrome_WidgetWin_0");
    }
    public static IntPtr[] Find(uint id) {
        List<IntPtr> found=new List<IntPtr>();
        if(!EnumWindows(delegate(IntPtr h,IntPtr unused){if(Matches(h,id))found.Add(h);return true;},IntPtr.Zero))return new IntPtr[0];
        return found.ToArray();
    }
    public static bool RestoreExisting(IntPtr h,uint id,long expectedCreated,string expectedPath) {
        IntPtr process=OpenProcess(0x00101000,false,id); // synchronize + query limited; never terminate access
        if(process==IntPtr.Zero)return false;
        try {
            long c,e,k,u; StringBuilder path=new StringBuilder(32768);uint size=(uint)path.Capacity;
            if(WaitForSingleObject(process,0)!=258 || !GetProcessTimes(process,out c,out e,out k,out u) || c!=expectedCreated || !QueryFullProcessImageName(process,0,path,ref size) || !String.Equals(path.ToString(),expectedPath,StringComparison.OrdinalIgnoreCase) || !Matches(h,id))return false;
            // Reversible window recovery only, never WM_CLOSE (this app's X hides it).
            if(IsIconic(h))ShowWindowAsync(h,9);
            else if(!IsWindowVisible(h))ShowWindowAsync(h,5);
            SetForegroundWindow(h);return true;
        } finally { CloseHandle(process); }
    }
}
'@
        } catch { Write-Host '无法加载安全窗口定位组件；未操作任何进程。请正常退出北通软件，或反馈当前阻塞类别。'; return }
    }
    $sha='42F69EC4345574620E75A2B1C1CAC73B2B551C504BA2E76C249A9EE37B816EDF'
    $targets=@()
    foreach ($proc in @($block | Where-Object { $_.ProcessName -eq 'betopgame' })) {
        try {
            $path=$proc.Path; $born=$proc.StartTime.ToFileTimeUtc()
            if (!$path -or !$path.EndsWith('\bin\electron1.7.12\betopgame.exe',[StringComparison]::OrdinalIgnoreCase)) { continue }
            $windows=@([BetopSafeWindow20261225]::Find([uint32]$proc.Id))
            if ($windows.Count -eq 0) { continue }
            if ((Get-Item -LiteralPath $path -ErrorAction Stop).Length -ne 56338848) { continue }
            if ((Get-FileHash -LiteralPath $path -Algorithm SHA256 -ErrorAction Stop).Hash -ne $sha) { continue }
            foreach ($window in $windows) {
                $targets+= [pscustomobject]@{ Id=$proc.Id; Created=$born; Path=$path; Window=$window }
            }
        } catch { continue }
    }
    if ($targets.Count -ne 1) {
        Write-Host '没有找到唯一且可核实的北通官方主窗口；不会随意结束后台。' -ForegroundColor Yellow
        Write-Host '请正常退出 Pad2Wheel。北通请先确认没有固件升级/设置写入、重要设置已保存，再从官方托盘（小箭头）选择真正退出。若没有退出入口，仅在能明确确认这些条件时正常重启电脑，开机后不要打开北通；不确定就不要重启，反馈上面的阻塞类别。'
        return
    }
    try { $fresh=@(Get-Blockers) } catch { Write-Host '进程状态无法复核，停止。'; return }
    if (@($fresh | Where-Object { $_.ProcessName -in @('betopfirmwareext','bootcommander') }).Count) { Write-Host '出现固件/启动辅助进程，停止。'; return }
    $t=$targets[0]
    if (-not [BetopSafeWindow20261225]::RestoreExisting($t.Window,[uint32]$t.Id,[long]$t.Created,$t.Path)) { Write-Host '目标窗口已改变或无法恢复，不进行任何关闭。'; return }
    Write-Host '已尝试显示原有北通主窗口。确认没有固件升级且重要设置已保存后，请在北通原软件选择真正退出（托盘右键菜单；窗口右上角 X 只隐藏）。本脚本不结束任何进程。' -ForegroundColor Cyan
    Write-Host '正在等待相关进程自然退出（最多60秒；如需升级或保存，不要着急退出）。'
    $until=(Get-Date).AddSeconds(60)
    while ((Get-Date) -lt $until) {
        Start-Sleep -Milliseconds 500
        try { $now=@(Get-Blockers) } catch { Write-Host '进程状态无法复核，停止。'; return }
        if ($now.Count -eq 0) { Write-Host '北通与 Pad2Wheel 相关进程均已退出！现在直接运行原 mini v2。' -ForegroundColor Green; return }
        if (@($now | Where-Object { $_.ProcessName -in @('betopfirmwareext','bootcommander') }).Count) { Write-Host '出现固件/启动辅助进程，停止等待；不要退出或拔设备。'; return }
    }
    try { Show-Blockers @(Get-Blockers) } catch { Write-Host '最终进程状态无法确认。'; return }
    Write-Host '仍有阻塞进程，未强制关闭。先正常退出 Pad2Wheel。北通仅在明确没有固件升级/设置写入且重要配置已保存时，才可正常重启电脑；开机后不要打开北通。不确定则不要重启，反馈当前类别。' -ForegroundColor Yellow
}
