# Pad2Wheel G7 Pro 109C read-only diagnostic, v1.0.0
Standalone investigation only. No Pad2Wheel production source modified.
Uses the RC1 (a10f1b920747d8dc95b1fe240ce7d750cb83dccd) GameInput v3 loader, PnP ancestry proof, and COM discovery/lifetime logic. SDK 3.5.283 generic controller metadata and state ABI. A distinct 109C physical stock dc1-controller root is required; more than one matching endpoint fails closed.
No vJoy, no DeviceIO writes, no service/driver setup, no admin, no settings storage, no network. HidHide control handle uses GENERIC_READ and only four documented GET operations. The only file written is a new timestamped TXT beside the probe. HidHide booleans describe the probe process path, not the original application whitelist, so a false or unknown result does not establish the original process's access. Does not enumerate or log unrelated apps or device paths. Label indexes/counts plus per-window aggregates only; no serial, identity fingerprint, raw device paths, packet trace, unrelated keyboard input, or full time series. It is diagnostic, not a mapper, and does not claim buttons or pedal compatibility. Any button observed in a trigger action window is reported but no button function is inferred.

Usage: close Pad2Wheel and games, leave only the G7 Pro on, double-click EXE (ordinary user, no Run As Administrator), press Enter to start; follow five Chinese instructions: all released; fully hold LT only; fully hold RT only; both fully held; all released. Each prompt permits 1.5s for action, samples for 1.8s, checks the physical root. Total about 18s. Send only G7-109C-诊断-*.txt; close with Enter. If a player did not complete a phase, the aggregate is not proof. No data/shared axis/inconclusive is not a request to repeat.
INDEPENDENT_OBSERVED means clearly distinct and stable raw axis responses during instructed phases, not a completed semantic button mapping. Shared-axis results cannot reconstruct simultaneous pedals. Metadata labels determine only declared semantics; they do not override physical proof.
GIP excluded: existing service requires Administrator and LocalSystem service, opens XboxGIP_Admin with GENERIC_READ|GENERIC_WRITE, performs subscription/enumeration IOCTLs and heartbeat writes. Existing parser only counts command 0x20, and Windows delivery has not been proven.
Build on GitHub windows runner with SDK 10.0.405:
```powershell
dotnet build Probe.csproj -c Release
dotnet bin/Release/net10.0-windows/Pad2Wheel-G7-ReadOnly-Probe.dll --self-test
dotnet publish Probe.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -o out
Get-FileHash out/Pad2Wheel-G7-ReadOnly-Probe.exe -Algorithm SHA256
```
Use only the .exe (not source/build files) if approved for player. No upload/release has been done.
Local build target net10.0-windows succeeded 0 warnings/errors; synthetic evaluation tested independent axes, shared axis, missing phase data, inconsistent both-action. Native Windows hardware and UI not executed on Linux. Standalone publishing requires Windows x64 .NET runtime from NuGet.
