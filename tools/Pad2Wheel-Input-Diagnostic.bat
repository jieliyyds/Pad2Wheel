@echo off
setlocal DisableDelayedExpansion
set "P2W_DIAG_SELF=%~f0"
set "P2W_DIAG_MODE="
if "%~1"=="--self-test" set "P2W_DIAG_MODE=self-test"
if "%~1"=="--smoke" set "P2W_DIAG_MODE=smoke"
if "%~1"=="--save-smoke" set "P2W_DIAG_MODE=save-smoke"
set "P2W_PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if exist "%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe" set "P2W_PS=%SystemRoot%\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
"%P2W_PS%" -NoProfile -NonInteractive -Command "$ErrorActionPreference='Stop'; try { $s=[IO.File]::ReadAllText($env:P2W_DIAG_SELF); $a=$s -split '(?m)^# === P2W-DIAG SCRIPT ===\r?$',2; if($a.Count -ne 2){exit 1}; & ([ScriptBlock]::Create($a[1])); exit 0 } catch { if($env:GITHUB_ACTIONS -eq 'true' -and $env:P2W_DIAG_MODE){ Write-Host $_.Exception.ToString() }; Write-Output 'P2W-DIAG could not run. No settings were changed.'; exit 1 }"
set "P2W_STATUS=%errorlevel%"
if not defined P2W_DIAG_MODE pause
exit /b %P2W_STATUS%
# === P2W-DIAG SCRIPT ===
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetDirectoryName($env:P2W_DIAG_SELF)
$mode = $env:P2W_DIAG_MODE

# Allow-list static labels; never append a raw log line, message, stack or path.
function Convert-Trace([string[]]$lines) {
    $recent = New-Object 'System.Collections.Generic.List[string]'
    foreach ($line in $lines) {
        if ($line -notmatch '^\d{4}-\d{2}-\d{2} .+? PID=\d+ (.+)$') { continue }
        $body = $Matches[1]
        $tag = switch -regex ($body) {
            '^desktop started(?: after administrator confirmation)?$' { 'APP_START'; break }
            '^desktop closed normally$' { 'APP_CLOSE'; break }
            '^checking vJoy$' { 'VJOY_CHECK_START'; break }
            '^vJoy checked, binding inputs: steering=' {
                if ($body -match '^vJoy checked, binding inputs: steering=(?:.{0,2})?(?:\u98DE\u667A|\u51B0\u539F\u72FC)') { 'VJOY_CHECK_OK; STEERING=FLYDIGI' }
                elseif ($body -match '^vJoy checked, binding inputs: steering=.*\bG7\b') { 'VJOY_CHECK_OK; STEERING=G7' }
                else { 'VJOY_CHECK_OK; STEERING=OTHER' }; break
            }
            '^input ready=(True|False) motionAgeMs=-?\d+ pad=(True|False) ambiguous=(True|False) stage=([0-5])$' {
                'INPUT_READY='+$Matches[1]+'; PAD='+$Matches[2]+'; MULTIPLE='+$Matches[3]+'; STAGE='+$Matches[4]; break
            }
            '^acquiring vJoy device$' { 'VJOY_ACQUIRE_START'; break }
            '^vJoy device acquired$' { 'VJOY_ACQUIRE_OK'; break }
            '^vJoy device released$' { 'VJOY_RELEASE'; break }
            '^motion overflow or buffer discontinuity$' { 'MOTION_INTERRUPTED'; break }
            '^control stopped neutral=(True|False) service=(True|False) released=(True|False)$' { 'CONTROL_STOPPED'; break }
            '^(?:control stopped after error|desktop unhandled error|control worker could not run) [A-Za-z0-9.]+ (0x[0-9A-Fa-f]{8})$' {
                if($body.StartsWith('desktop unhandled error')) {'APP_UNHANDLED '+$Matches[1]}
                else {'CONTROL_ERROR '+$Matches[1]}; break
            }
        }
        if ($tag -eq 'APP_START') { $recent.Clear() }
        if ($tag) { $recent.Add($tag) }
    }
    $recent | Select-Object -Last 28
}

if ($mode -eq 'self-test') {
    $stem = '2026-12-21 11:00:00.000 +08:00 PID=456 '
    $f = @('desktop started','checking vJoy',
        'vJoy checked, binding inputs: steering=G7 Pro / C:\Users\Alice\example',
        'input ready=True motionAgeMs=12 pad=True ambiguous=False stage=4',
        'control stopped after error G7Probe.UserIssue 0x80131500',
        'C:\Users\Alice HID\VID_1234&PID_5678\SERIAL_X PRIVATE@EMAIL.TEST',
        'control stopped neutral=True service=True released=True') | ForEach-Object { $stem+$_ }
    $expected = @('APP_START','VJOY_CHECK_START','VJOY_CHECK_OK; STEERING=G7',
        'INPUT_READY=True; PAD=True; MULTIPLE=False; STAGE=4','CONTROL_ERROR 0x80131500','CONTROL_STOPPED')
    if ((@(Convert-Trace $f) -join '|') -cne ($expected -join '|')) { throw 'Sanitizer mismatch' }
    Write-Output 'SANITIZER_OK'
    return
}

$report = New-Object 'System.Collections.Generic.List[string]'
$report.Add('Pad2Wheel input diagnostic r1')
$report.Add('SUMMARY=CHECK: vJoy status unconfirmed. Controller capability does not confirm gyro packets or game output.')
$report.Add('No signal is sent to vJoy or games. No serial numbers, paths, or logs are exported as-is.')
$win = Get-ItemProperty -LiteralPath 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion'
if ($win.CurrentBuildNumber -match '^\d{4,6}$' -and [string]$win.UBR -match '^\d{1,6}$') {
    $report.Add('WINDOWS_BUILD='+$win.CurrentBuildNumber+'.'+$win.UBR)
} else { $report.Add('WINDOWS_BUILD=unknown') }

$app = Join-Path $root 'Pad2Wheel.exe'
$hasApp = Test-Path -LiteralPath $app -PathType Leaf
$flavor = 'UNCONFIRMED'
if (!$hasApp) {
    $report.Add('PAD2WHEEL_EXE=not next to BAT; move BAT into the extracted Pad2Wheel folder and run it there.')
} else {
    $fv = [Diagnostics.FileVersionInfo]::GetVersionInfo($app)
    $report.Add('PAD2WHEEL_FILE_VERSION='+(@($fv.FileMajorPart,$fv.FileMinorPart,$fv.FileBuildPart,$fv.FilePrivatePart) -join '.'))
}
if ([IntPtr]::Size -eq 8) {
    if (-not ('P2WLabReadOnly.IceWolf4' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Threading;

namespace P2WLabReadOnly {
    public static class IceWolf4 {
        [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern IntPtr LoadLibraryExW(string name, IntPtr file, uint flags);
        [DllImport("kernel32.dll", CharSet=CharSet.Ansi, ExactSpelling=true)]
        static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll", ExactSpelling=true)]
        static extern int FreeLibrary(IntPtr module);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int Version();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte Init(uint flags);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte Hint(string key, string value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr Pads(out int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr Pad(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate ushort Id(uint id);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Action();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void PointerAction(IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int State(IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate byte Sensor(IntPtr p, int kind);
        static T Get<T>(IntPtr module, string name) where T : class {
            IntPtr p = GetProcAddress(module, name);
            if (p == IntPtr.Zero) throw new EntryPointNotFoundException();
            return (T)(object)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
        }
        [StructLayout(LayoutKind.Sequential, Size=16)] struct XState { }
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] delegate uint XGet(uint slot, out XState state);
        public static string[] XInput() {
            var result=new List<string>();
            var mod=LoadLibraryExW("xinput1_4.dll",IntPtr.Zero,0x800);
            if (mod==IntPtr.Zero) { result.Add("XINPUT_SYSTEM_DLL_UNAVAILABLE");return result.ToArray(); }
            try {
                var read=Get<XGet>(mod,"XInputGetState");
                for(uint i=0;i<4;i++) {
                    XState ignored;
                    result.Add("XINPUT_SLOT_"+i+"="+read(i,out ignored));
                }
            } finally { FreeLibrary(mod); }
            return result.ToArray();
        }
        public static bool DllPinned(string file) {
            string v;
            using(var hash=System.Security.Cryptography.SHA256.Create())
            using(var data=File.OpenRead(file))
                v=BitConverter.ToString(hash.ComputeHash(data)).Replace("-","");
            return String.Equals(v,"8696294431be61b2e91ccfc3dda9378f50415f10a961c21dfa25b1a580566dbf",StringComparison.OrdinalIgnoreCase);
        }
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return:MarshalAs(UnmanagedType.Bool)] delegate bool VEnabled();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return:MarshalAs(UnmanagedType.Bool)] delegate bool VMatch(out ushort dll, out ushort driver);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int VNumber(uint dev);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return:MarshalAs(UnmanagedType.Bool)] delegate bool VAxis(uint dev, uint usage);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        [return:MarshalAs(UnmanagedType.Bool)] delegate bool VRange(uint dev, uint usage, out int value);
        static bool GoodRange(VRange low,VRange high,uint axis) {
            int min,max;
            return low(1,axis,out min) && high(1,axis,out max) && min>=0 && max>min;
        }

        public static string[] VJoy(out bool ready) {
            ready=false;
            var r=new List<string>();
            string home=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if(String.IsNullOrEmpty(home)) { r.Add("VJOY_INTEROP_PATH_UNAVAILABLE"); return r.ToArray(); }
            string file=Path.Combine(home,"vJoy","x64","vJoyInterface.dll");
            try {
                using(var svc=Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\vjoy",false))
                    r.Add("VJOY_DRIVER_SERVICE_MARKER=" + (svc==null?"absent":"present"));
            } catch { r.Add("VJOY_DRIVER_SERVICE_MARKER=unavailable"); }
            // Same official default DLL as Pad2Wheel; never load DLL from package/current dir.
            r.Add("VJOY_DEFAULT_DLL="+(File.Exists(file)?"present":"absent"));
            if(!File.Exists(file)) { r.Add("VJOY_STATUS_UNAVAILABLE_NO_DEFAULT_DLL"); return r.ToArray(); }
            for(string path=file; !String.Equals(path,home,StringComparison.OrdinalIgnoreCase); path=Path.GetDirectoryName(path)) {
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0) {
                    r.Add("VJOY_STATUS_UNAVAILABLE_LINK_PATH");return r.ToArray();
                }
            }
            var mod=LoadLibraryExW(file,IntPtr.Zero,0x900);
            if(mod==IntPtr.Zero) { r.Add("VJOY_STATUS_UNAVAILABLE_LOAD_FAILED");return r.ToArray(); }
            try {
                bool enabled=Get<VEnabled>(mod,"vJoyEnabled")();
                ushort dll,driver;
                bool match=Get<VMatch>(mod,"DriverMatch")(out dll,out driver);
                r.Add("VJOY_ENABLED="+Bool(enabled));
                r.Add("VJOY_DLL_API="+dll.ToString("X4")+"; DRIVER_API="+(driver==0?"unavailable":driver.ToString("X4"))+"; MATCH="+Bool(match)+"; APP_EXPECTS=0222");
                if(!enabled) { r.Add("VJOY_DEVICE_1=unavailable (driver disabled)"); return r.ToArray(); }
                int status=Get<VNumber>(mod,"GetVJDStatus")(1);
                r.Add("VJOY_DEVICE_1="+(status==0?"owned-in-this-process":status==1?"available":status==2?"busy":status==3?"missing":"unknown"));
                if(status>2 || status<0) { r.Add("VJOY_AXES_BUTTONS=unavailable");return r.ToArray(); }
                var axis=Get<VAxis>(mod,"GetVJDAxisExist");
                var low=Get<VRange>(mod,"GetVJDAxisMin");
                var high=Get<VRange>(mod,"GetVJDAxisMax");
                bool x=axis(1,0x30),y=axis(1,0x31),z=axis(1,0x32);
                bool xr=x && GoodRange(low,high,0x30),yr=y && GoodRange(low,high,0x31),zr=z && GoodRange(low,high,0x32);
                int buttons=Get<VNumber>(mod,"GetVJDButtonNumber")(1);
                r.Add("VJOY_X="+Bool(x)+"; Y="+Bool(y)+"; Z="+Bool(z)+"; BUTTONS="+(buttons<0?"unavailable":buttons.ToString())+"; REQUIRED=14+; RECOMMENDED=16+");
                r.Add("VJOY_VALID_RANGE_X="+Bool(xr)+"; Y="+Bool(yr)+"; Z="+Bool(zr));
                if(buttons>=14 && buttons<16) r.Add("VJOY_BUTTONS_OK_BELOW_16_RECOMMENDED");
                ready=VReady(enabled, match && dll==0x0222 && driver==0x0222,status,xr,yr,zr,buttons);
            } catch (EntryPointNotFoundException) { r.Add("VJOY_STATUS_UNAVAILABLE_API"); }
            // Like the application, hold the notification module until process exit.
            return r.ToArray();
        }
        static bool VReady(bool enabled,bool match,int status,bool x,bool y,bool z,int buttons) {
            return enabled && match && status==1 && x && y && z && buttons>=14;
        }
        public static bool VerifyChecks() {
            return VReady(true,true,1,true,true,true,16)
                && !VReady(false,true,1,true,true,true,16)
                && !VReady(true,false,1,true,true,true,16)
                && !VReady(true,true,2,true,true,true,16)
                && !VReady(true,true,3,true,true,true,16)
                && !VReady(true,true,1,true,false,true,16)
                && VReady(true,true,1,true,true,true,14)
                && VReady(true,true,1,true,true,true,15)
                && !VReady(true,true,1,true,true,true,13);
        }
        static string Bool(bool v) { return v ? "yes" : "no"; }
        static bool Has(string s, string f) { return s.IndexOf(f,StringComparison.OrdinalIgnoreCase) >= 0; }
        static string PublicLabel(string s) {
            if (String.Equals(s, "Flydigi Direwolf 4", StringComparison.OrdinalIgnoreCase)) return "Flydigi Direwolf 4";
            if (Has(s,"Direwolf") || Has(s,"Flydigi")) return "Flydigi (other SDL name)";
            if (Has(s,"Xbox") || Has(s,"XInput") || Has(s,"XBOX 360")) return "Xbox / XInput";
            if (Has(s,"vJoy")) return "vJoy";
            if (Has(s,"Nintendo") || Has(s,"Switch")) return "Nintendo / Switch";
            return s.Length == 0 ? "(empty)" : "(other SDL name)";
        }
        static bool TargetIds(ushort v, ushort p) {
            return v == 0x04b4 && p == 0x2412 || v == 0x37d7 && (p == 0x2401 || p == 0x2501 || p == 0x2502);
        }
        static bool RelevantDevice(ushort v, ushort p, string label) {
            return Has(label,"Flydigi") || TargetIds(v,p) || v==0x3537;
        }
        public static bool VerifySdlPrivacy() {
            return !RelevantDevice(0x045e,0x028e,PublicLabel("Xbox serial ABC123"))
                && !RelevantDevice(0x1234,0x9999,PublicLabel("someone"))
                && RelevantDevice(0x3537,0x6701,PublicLabel("GameSir"))
                && RelevantDevice(0x04b4,0x2412,PublicLabel("unknown"))
                && RelevantDevice(0x37d7,0x7890,PublicLabel("Flydigi Direwolf 4"));
        }
        public static string[] Run(string dll) {
            var report = new List<string> { "P2W-DW4 receiver check r1" };
            // Load only the exact provided original SDL, with no PATH/CWD for dependencies.
            var mod = LoadLibraryExW(dll, IntPtr.Zero, 0x900);
            if (mod == IntPtr.Zero) { report.Add("SDL load=failed"); return report.ToArray(); }
            Action quit = null;
            try {
                int version = Get<Version>(mod,"SDL_GetVersion")();
                report.Add("SDL version=" + version);
                if (version != 3005002) return report.ToArray();
                var hint = Get<Hint>(mod,"SDL_SetHint");
                report.Add("SDL HIDAPI Flydigi hint applied=" + Bool(hint("SDL_JOYSTICK_HIDAPI_FLYDIGI","1")!=0));
                hint("SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS","1");
                var stop = Get<Action>(mod,"SDL_Quit");
                if (Get<Init>(mod,"SDL_InitSubSystem")(0x2000)==0) {
                    report.Add("SDL gamepad init=failed"); return report.ToArray();
                }
                quit = stop;
                var list = Get<Pads>(mod,"SDL_GetGamepads");
                var joysticks = Get<Pads>(mod,"SDL_GetJoysticks");
                var update = Get<Action>(mod,"SDL_UpdateGamepads");
                var free = Get<PointerAction>(mod,"SDL_free");
                var name = Get<Pad>(mod,"SDL_GetJoystickNameForID");
                var vendor = Get<Id>(mod,"SDL_GetGamepadVendorForID");
                var product = Get<Id>(mod,"SDL_GetGamepadProductForID");
                var open = Get<Pad>(mod,"SDL_OpenGamepad");
                var close = Get<PointerAction>(mod,"SDL_CloseGamepad");
                var conn = Get<State>(mod,"SDL_GetGamepadConnectionState");
                var sensor = Get<Sensor>(mod,"SDL_GamepadHasSensor");
                var timer = Stopwatch.StartNew();
                while(timer.ElapsedMilliseconds < 3000) {
                    update();
                    Thread.Sleep(25);
                }
                int stickCount;
                var stick = joysticks(out stickCount);
                if(stick!=IntPtr.Zero) {
                    report.Add("SDL joysticks=" + stickCount);
                    free(stick);
                } else report.Add("SDL joystick enumeration unavailable");
                int count;
                var ids = list(out count);
                if (ids == IntPtr.Zero) {
                    report.Add("SDL gamepad enumeration unavailable");
                    return report.ToArray();
                }
                int exact=0, wireless=0, both=0, other=0;
                try {
                    report.Add("SDL gamepads=" + count);
                    for(int i=0;i<count && i<16;i++) {
                        var id=unchecked((uint)Marshal.ReadInt32(ids,i*4));
                        ushort v=vendor(id), p=product(id);
                        // Only canonical model/family labels; never dump arbitrary names or identifiers.
                        string label=PublicLabel(Marshal.PtrToStringAnsi(name(id)) ?? "");
                        if(!RelevantDevice(v,p,label)) { other++; continue; }
                        bool matches=TargetIds(v,p) && label=="Flydigi Direwolf 4";
                        if(matches) exact++;
                        var line=String.Format("#{0} {1} VID={2:X4} PID={3:X4} id-match={4} target={5}",
                            i+1,label,v,p,Bool(TargetIds(v,p)),Bool(matches));
                        // Probe capabilities only for Flydigi/Direwolf candidates or
                        // known overlapping receiver IDs. Leave unrelated gamepads alone.
                        if (!Has(label,"Flydigi")) { report.Add(line+"; not opened"); continue; }
                        var pad=open(id);
                        if (pad==IntPtr.Zero) { report.Add(line+"; open=no"); continue; }
                        try {
                            int state=conn(pad);
                            bool g=sensor(pad,2)!=0,a=sensor(pad,1)!=0;
                            if(matches && state==2) { wireless++; if(g && a) both++; }
                            report.Add(line+"; open=yes link="+(state==2?"wireless":state==1?"wired":state==0?"unknown":"invalid")+" gyro="+Bool(g)+" accel="+Bool(a));
                        } finally { close(pad); }
                    }
                    if(count>16) report.Add("More than 16 gamepads; unplug others and retry.");
                    report.Add("Unrelated SDL gamepads omitted="+other);
                    report.Add("Exact match="+exact+"; exact wireless="+wireless+"; exact wireless with both sensors="+both);
                    report.Add("Sensor capabilities only; no motion sampling or vJoy output.");
                } finally { free(ids); }
            } catch (Exception e) {
                report.Add("SDL probe failed (" + e.GetType().Name + ").");
            } finally {
                if (quit!=null) quit();
                FreeLibrary(mod);
            }
            return report.ToArray();
        }
    }
}
'@
    }
    if (-not [P2WLabReadOnly.IceWolf4]::VerifyChecks()) { throw 'vJoy gate self-check failed' }
    if (-not [P2WLabReadOnly.IceWolf4]::VerifySdlPrivacy()) { throw 'Device filter self-check failed' }
    if ($mode -eq 'smoke') { $report.Add('VJOY_LOGIC_OK'); $report.Add('SDL_DEVICE_FILTER_OK') }
    try {
        $vReady=$false
        foreach ($line in [P2WLabReadOnly.IceWolf4]::VJoy([ref]$vReady)) { $report.Add($line) }
        if ($vReady) { $report[1]='SUMMARY=vJoy READY (read-only, device 1); controller and actual game output still need testing.' }
        else { $report[1]='SUMMARY=CHECK vJoy: see VJOY_ lines. Driver presence alone does not mean ready.' }
    } catch { $report.Add('VJOY_STATUS_UNAVAILABLE_READ_FAILED') }
    try { foreach ($line in [P2WLabReadOnly.IceWolf4]::XInput()) { $report.Add($line) } }
    catch { $report.Add('XINPUT_CHECK_FAILED') }
    $dll = Join-Path $root 'SDL3.dll'
    if (!$hasApp) { $report.Add('SDL_SKIPPED_NO_APP') }
    elseif (!(Test-Path -LiteralPath $dll -PathType Leaf)) { $flavor='G7_OR_STABLE'; $report.Add('SDL_NOT_PRESENT (normal for G7-only stable build)') }
    elseif (![P2WLabReadOnly.IceWolf4]::DllPinned($dll)) {
        $report.Add('SDL_SKIPPED_UNKNOWN_HASH')
    } else {
        $flavor='ICEWOLF4_LAB'
        foreach ($line in [P2WLabReadOnly.IceWolf4]::Run($dll)) { $report.Add($line) }
    }
} else { $report.Add('NATIVE_CHECK_NEEDS_X64') }

if ($mode -ne 'smoke') {
    # Optional live enumeration: only known gamepad vendors, VID/PID/interface,
    # never InstanceId, raw names, serial suffix, parent path, or unrelated USB devices.
    try {
        $pnp = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\Modules\PnpDevice\PnpDevice.psd1'
        if (!(Test-Path -LiteralPath $pnp -PathType Leaf)) { throw 'PnP module unavailable' }
        Import-Module -Name $pnp -ErrorAction Stop
        $seen = @(PnpDevice\Get-PnpDevice -PresentOnly | ForEach-Object {
            if ($_.InstanceId -match '^(?:USB|HID)\\VID_(3537|04B4|37D7)&PID_([0-9A-F]{4})(?:&MI_([0-9A-F]{2}))?(?:&|\\|$)') {
                $v=$Matches[1].ToUpperInvariant(); $p=$Matches[2].ToUpperInvariant()
                $mi=if($Matches[3]){$Matches[3].ToUpperInvariant()}else{'--'}
                if($v -ne '04B4' -or $p -eq '2412') { 'PNP_VID='+$v+'; PID='+$p+'; MI='+$mi }
            }
        } | Sort-Object -Unique | Select-Object -First 16)
        if (!$seen.Count) { $report.Add('PNP_RECOGNIZED_VENDOR=none') }
        else { foreach ($line in $seen) { $report.Add($line) } }
    } catch { $report.Add('PNP_READ_UNAVAILABLE') }

    $profiles = @(
        @{ label='G7_OR_STABLE'; local='OpenBot\G7ProWheel\V1\g7pro-trace.txt' },
        @{ label='ICEWOLF4_LAB'; local='OpenBot\Pad2Wheel-Labs\Direwolf4Receiver\g7pro-trace.txt' })
    $report.Add('TRACE_SOURCE_HINT='+$flavor)
    foreach ($lane in $profiles | Where-Object {$_.label -eq $flavor}) {
        $trace=Join-Path $env:LOCALAPPDATA $lane.local
        try {
            if (Test-Path -LiteralPath $trace -PathType Leaf) {
                $tags=@(Convert-Trace (Get-Content -LiteralPath $trace -Tail 120 -Encoding UTF8))
                $report.Add('LAST_TRACE_'+$lane.label+'; '+$tags.Count+' recognized lines')
                foreach($line in $tags) { $report.Add($line) }
            } else { $report.Add('LAST_TRACE_'+$lane.label+'=absent') }
        } catch { $report.Add('LAST_TRACE_'+$lane.label+'=unavailable') }
    }
}
$report | Write-Output
if ($mode -eq 'smoke') { return }
$fileName = 'Pad2Wheel-input-report-'+[DateTime]::Now.ToString('yyyyMMdd-HHmmss')+'-'+[Guid]::NewGuid().ToString('N').Substring(0,6)+'.txt'
try {
    [IO.File]::WriteAllLines((Join-Path $root $fileName),$report.ToArray(),[Text.Encoding]::UTF8)
    Write-Output ('Saved next to this BAT: '+$fileName)
} catch { Write-Output 'Unable to save next to the BAT. You can copy the report above.' }
