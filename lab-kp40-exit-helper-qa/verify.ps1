$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSEdition -ne 'Desktop') { throw 'Expected Windows PowerShell 5.1 Desktop' }
$scriptPath = Join-Path $PSScriptRoot 'Locate-Betop.ps1'
$raw = [IO.File]::ReadAllText($scriptPath, [Text.Encoding]::UTF8)
$tokens=$null; $parseErrors=$null
$ast=[Management.Automation.Language.Parser]::ParseInput($raw,[ref]$tokens,[ref]$parseErrors)
if ($parseErrors.Count) { throw ($parseErrors | Out-String) }
$commands=@($ast.FindAll({ param($x) $x -is [Management.Automation.Language.CommandAst] },$true) | ForEach-Object { $_.GetCommandName() })
if (@($commands | Where-Object { $_ -in @('Stop-Process','taskkill','taskkill.exe','Stop-Computer','Restart-Computer','Invoke-Expression','Invoke-Command') }).Count) { throw 'Unexpected destructive/remote command' }
$script=[ScriptBlock]::Create($raw)
$known=@('betopgame','aipan70','betopfirmwareext','bootcommander','pad2wheel','g7pro','g7pro.motion')
if (@(Get-Process | Where-Object { $known -contains $_.ProcessName }).Count) { throw 'QA runner unexpectedly has a real blocker; do not operate' }
$report=(& $script 6>&1 | Out-String)
if ($report -notmatch 'mini v2' -or $report -match '无法') { throw ("No-target path failed: "+$report) }
Write-Host 'PASS: exact paste script parses in Windows PowerShell 5.1 and no-target path returns without action.'

$shortRaw=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Check-Blockers.ps1'),[Text.Encoding]::UTF8)
$shortTokens=$null; $shortErrors=$null
[void][Management.Automation.Language.Parser]::ParseInput($shortRaw,[ref]$shortTokens,[ref]$shortErrors)
if($shortErrors.Count){throw ($shortErrors|Out-String)}
$shortReport=(& ([ScriptBlock]::Create($shortRaw)) 6>&1|Out-String)
if($shortReport -notmatch 'mini v2'){throw 'Short read-only check failed'}
Write-Host 'PASS: short read-only one-paste process check, actual Windows PowerShell 5.1 no-blocker path.'

# Compile solely the actual helper block. Never launch the vendor executable.
$match=[regex]::Match($raw,"(?ms)Add-Type\s+-ErrorAction Stop\s+-TypeDefinition\s+@'\r?\n(?<cs>.*?)\r?\n'@")
if (!$match.Success) { throw 'Could not extract exact Win32 window helper' }
$helper=$match.Groups['cs'].Value
if ($helper -match 'extern\s+\w+\s+(TerminateProcess|PostMessage\w*|SendMessage\w*)\s*\(') { throw 'Unexpected process termination or message sending API' }
Add-Type -TypeDefinition $helper -ErrorAction Stop

# Our own process creates two deliberately synthetic windows and destroys only those.
Add-Type -ErrorAction Stop -TypeDefinition @'
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
public static class P2WOwnedFixture {
    private delegate IntPtr WndProc(IntPtr h,uint m,IntPtr w,IntPtr l);
    private static readonly WndProc callback=DefWindowProc;
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct WNDCLASS {
        public uint style; public WndProc proc; public int clsExtra,winExtra; public IntPtr inst,icon,cursor,background;
        [MarshalAs(UnmanagedType.LPWStr)] public string menu;
        [MarshalAs(UnmanagedType.LPWStr)] public string cls;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr h; public uint m; public UIntPtr w; public IntPtr l; public uint time; public int x,y; public uint lPrivate; }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string s);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern ushort RegisterClass(ref WNDCLASS cls);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr DefWindowProc(IntPtr h,uint m,IntPtr w,IntPtr l);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern IntPtr CreateWindowEx(uint e,string cls,string title,uint style,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr inst,IntPtr param);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool PeekMessage(out MSG m,IntPtr h,uint min,uint max,uint flags);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG m);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern IntPtr DispatchMessage(ref MSG m);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
    private static bool registered;
    public static IntPtr Make(string title) {
        IntPtr inst=GetModuleHandle(null);
        if(!registered) {
            WNDCLASS c=new WNDCLASS(); c.proc=callback;c.inst=inst;c.cls="Chrome_WidgetWin_1";
            if(RegisterClass(ref c)==0) throw new Exception("Own fixture RegisterClass: "+Marshal.GetLastWin32Error());
            registered=true;
        }
        IntPtr result=CreateWindowEx(0,"Chrome_WidgetWin_1",title,0x00CF0000,100,100,180,100,IntPtr.Zero,IntPtr.Zero,inst,IntPtr.Zero);
        if(result==IntPtr.Zero) throw new Exception("Own fixture window failed: "+Marshal.GetLastWin32Error());
        return result;
    }
    public static bool VisibleWithin(IntPtr h,int milliseconds) {
        Stopwatch sw=Stopwatch.StartNew();
        while(sw.ElapsedMilliseconds< milliseconds) {
            MSG m;
            while(PeekMessage(out m,IntPtr.Zero,0,0,1)){TranslateMessage(ref m);DispatchMessage(ref m);}
            if(IsWindowVisible(h)) return true;
            Thread.Sleep(20);
        }
        return IsWindowVisible(h);
    }
}
'@
$ownWindow=[IntPtr]::Zero; $otherWindow=[IntPtr]::Zero
try {
    $ownWindow=[P2WOwnedFixture]::Make('BetopGameMain')
    $otherWindow=[P2WOwnedFixture]::Make('P2W unrelated QA window')
    $me=Get-Process -Id $PID
    $created=$me.StartTime.ToFileTimeUtc()
    $mine=@([BetopSafeWindow20261225]::Find([uint32]$PID))
    if ($mine.Count -ne 1 -or $mine[0] -ne $ownWindow) { throw 'Find must match only exact own fixture title/class' }
    if ([BetopSafeWindow20261225]::RestoreExisting($ownWindow,[uint32]$PID,$created+100000,$me.Path)) { throw 'Creation-time mismatch accepted' }
    if ([BetopSafeWindow20261225]::RestoreExisting($ownWindow,[uint32]$PID,$created,($me.Path+'.wrong'))) { throw 'Image-path mismatch accepted' }
    if ([BetopSafeWindow20261225]::RestoreExisting($otherWindow,[uint32]$PID,$created,$me.Path)) { throw 'Wrong title accepted' }
    if ([P2WOwnedFixture]::IsWindowVisible($ownWindow) -or [P2WOwnedFixture]::IsWindowVisible($otherWindow)) { throw 'Unexpected fixture visibility' }
    if (![BetopSafeWindow20261225]::RestoreExisting($ownWindow,[uint32]$PID,$created,$me.Path)) { throw 'Exact own fixture refused' }
    if (![P2WOwnedFixture]::VisibleWithin($ownWindow,2000)) { throw 'Own fixture did not become visible' }
    if ([P2WOwnedFixture]::IsWindowVisible($otherWindow)) { throw 'Unrelated fixture was touched' }
    Write-Host 'PASS: actual Win32 helper found and showed its own exact hidden window; wrong creation time, image path and title rejected. Foreground activation not asserted.'
} finally {
    if($otherWindow -ne [IntPtr]::Zero){[void][P2WOwnedFixture]::DestroyWindow($otherWindow)}
    if($ownWindow -ne [IntPtr]::Zero){[void][P2WOwnedFixture]::DestroyWindow($ownWindow)}
}

# Own, self-terminating mock executables. The actual script sees the process names
# but can never confuse them with the official SHA/path. No termination is used.
$fixtureDir=Join-Path $env:RUNNER_TEMP ('p2w-exit-qa-'+[Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixtureDir | Out-Null
$mockPath=Join-Path $fixtureDir 'betopgame.exe'
Add-Type -TypeDefinition 'public static class P2WMockExit { public static void Main(string[] a) { System.Threading.Thread.Sleep(int.Parse(a[0])); } }' -OutputAssembly $mockPath -OutputType ConsoleApplication -ErrorAction Stop
$updatePath=Join-Path $fixtureDir 'betopfirmwareext.exe'
Copy-Item -LiteralPath $mockPath -Destination $updatePath
$update=Start-Process -FilePath $updatePath -ArgumentList '8000' -PassThru
Start-Sleep -Milliseconds 500
$report=(& $script 6>&1 | Out-String)
if ($report -notmatch '固件' -or $update.HasExited) { throw ('Mock updater path failed: '+$report) }
if (!$update.WaitForExit(12000)) { throw 'Mock updater did not naturally exit' }
Write-Host 'PASS: actual script refused mock updater without ending it.'
$ordinary=Start-Process -FilePath $mockPath -ArgumentList '8000' -PassThru
Start-Sleep -Milliseconds 500
$report=(& $script 6>&1 | Out-String)
if ($report -notmatch '没有找到唯一' -or $ordinary.HasExited) { throw ('Unverified mock client path failed: '+$report) }
if (!$ordinary.WaitForExit(12000)) { throw 'Mock client did not naturally exit' }
Write-Host 'PASS: actual script refused unverified mock betopgame and did not end it.'

# Execute the exact bounded polling code, replacing only its observational
# Get-Blockers dependency with a fixture limited to one owned child process.
$pollStart=$raw.IndexOf('    $until=')
$pollEnd=$raw.LastIndexOf('}')
if ($pollStart -lt 0 -or $pollEnd -le $pollStart) { throw 'Polling source boundary missing' }
$poll=[ScriptBlock]::Create($raw.Substring($pollStart,$pollEnd-$pollStart))
$child=Start-Process -FilePath $mockPath -ArgumentList '1800' -PassThru
$script:ownedId=$child.Id
$report=(& {
    function Get-Blockers { @(Get-Process -Id $script:ownedId -ErrorAction SilentlyContinue) }
    function Show-Blockers($items) { throw 'Owned child should have exited naturally before timeout' }
    & $poll
} 6>&1 | Out-String)
if (!$child.HasExited -or $report -notmatch 'mini v2') { throw ('Exact poll fixture failed: '+$report) }
Write-Host 'PASS: exact bounded polling loop observed only its own child naturally exit and reached completion.'
Write-Host 'ALL PASS; no real vendor software/device used, no force-close, no package or publication.'
