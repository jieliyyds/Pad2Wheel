# Forza mapping inspector (development prototype, read-only)

Run the synthetic security/schema checks (no game installation required):
```
dotnet run --project tests/ForzaInspector/ForzaInspector.csproj
```

For a legitimate installation, with the game closed, select its real executable:
```
dotnet run --project tests/ForzaInspector/ForzaInspector.csproj -- Horizon5 Steam "<absolute path to ForzaHorizon5.exe>"
dotnet run --project tests/ForzaInspector/ForzaInspector.csproj -- Horizon5 XboxPc "<absolute path to XboxGames/Forza Horizon 5/Content/ForzaHorizon5.exe>"
dotnet run --project tests/ForzaInspector/ForzaInspector.csproj -- Motorsport2023 Steam "<absolute path to forza_steamworks_release_final.exe>"
```

The tool reads only installation media XML (ZIP for FH5/FH6, loose XML for Motorsport 2023 Steam). It requires expected executable/layout; no drive scans, WGS, player saves, output file modifications, registry changes, device disabling, auto-binding, or gameplay test. Xbox PC custom layout needs the Content directory and MicrosoftGame.config or expected XboxGames hierarchy. A path not matched is rejected instead of guessed.

A default gamepad candidate is evidence of a matching XML element and flag, **not** confirmed original Xbox default. Unknown elements/commands may remain unsupported. Numeric keys are not transferable across games. A missing driving action is explicitly reported; the tool does not generate playable templates. Reported bindings are scrubbed to action tokens, known input type, bounded index; no player profile names/IDs, paths, raw XML or device VID/PID.

Source references (algorithms rewritten independently; no game assets or third-party presets redistributed):
- FH5 Steam path: https://support.forza.net/hc/en-us/articles/4409461535251-FH5-Wheel-input-on-Steam
- FH5 Xbox PC path / independent device limitations: https://support.mozaracing.com/en/support/solutions/articles/70000625636-forza-horizon-4-5-ffb-configuration
- FH6 installation/archive tooling: https://github.com/Dxniel02/Horizon-SimTool (MIT); https://github.com/irpina/HorizonWheelWizard (MIT, includes FH5 Xbox install lookup but not Steam FH5 or native Xbox profile parser).
- Motorsport sample numeric key evidence (community custom MOZA profile only; not copied): https://github.com/RoyalShooter/Forza-Motorsport-Moza-R5ES-Mapping ; official default control semantics: https://support.forza.net/hc/en-us/articles/46524064744851-Forza-Motorsport-Accessibility-Support
- Steam Motorsport install path: https://github.com/roxrage/forza_moza_mapping

Before any classic configuration writer: verify original native profile/action IDs, platform/build/schema, actual vJoy raw index/polarity, remaining right-stick functions and Menu/View branch consistency; show exact preview, backup & rollback; individually test steering, both triggers and all available buttons including menus in the actual game. Existing FH4 numeric template is a different schema, do not reuse blindly.
