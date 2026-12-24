# Built-in game discovery presets

Includes 44 game presets, 51 exact Windows executable names. A preset means recognition/foreground routing only, not that the game accepts vJoy, that HidHide is required, or that one-click game configuration is available. FH4 retains its prior Steam verification; ETS2 retains prior settings. Other titles are unverified in actual gameplay. Defaults are editable starting values, not calibrated ranges. Generic launcher/process names, Steam, EA anticheat, and arbitrary wildcard matches are not included. A legacy/custom game.exe or launcher.exe may route only with an explicitly saved matching absolute path; no unqualified generic basename is sufficient. Forza's shared `forza_x64_release_final.exe` is not included without a user-confirmed custom absolute path; it appears across generations/editions (https://forums.forza.net/t/game-not-launching-anymore/71802). Xbox App builds may use different names. The additional Motorsport Xbox executable is eligible only under an explicitly selected Xbox App platform. AC menu is not offered as a new race target; existing saved paths must be reselected if they point to the menu.

Existing custom entries and removal records take precedence, even disabled entries. A selected absolute executable path narrows a preset to that exact file; removing this restriction is explicit. A logical game's aliases share one preset and disable switch. The actual foreground transition resets output. HidHide configuration retains the existing real-receiver gate and needs its own game path/verification.

| Title | Exact executable(s) | Publisher-supplied Steam metadata/depot, or official support |
|---|---|---|
| AC | acs.exe, acs_x86.exe, AssettoCorsa.exe (menu, historical alias; not offered as new race target) | https://steamdb.info/depot/244211/ ; https://steamdb.info/app/244210/config/ |
| ACC | AC2-Win64-Shipping.exe, acc.exe | https://steamdb.info/depot/805551/ ; https://steamdb.info/app/805550/config/ |
| EVO | AssettoCorsaEVO.exe | https://steamdb.info/app/3058630/config/ |
| FH5 | ForzaHorizon5.exe | https://steamdb.info/app/1551360/config/ |
| FH6 | forzahorizon6.exe | https://steamdb.info/app/2483190/config/ |
| Motorsport 2023 | forza_steamworks_release_final.exe (Steam); forza_gaming.desktop.x64_release_final.exe (Xbox App, community-confirmed process only) | https://steamdb.info/app/2440510/config/ ; https://steamdb.info/depot/2440511/ ; [official PC platform availability](https://www.xbox.com/en-US/games/forza-motorsport/) ; [SimXperience Xbox path](https://www.simxperience.com/forum/general-community-q-a-1/forza-motorsport-game-pass-1074) ; [Fanatec community](https://forum.fanatec.com/topic/11602-fanalab-doesnt-have-a-preset-for-forza-motorsports-and-default-settings-why/) |
| ATS | amtrucks.exe | https://steamdb.info/app/270880/config/ |
| F1 25 | F1_25.exe | https://steamdb.info/depot/3059524/ |
| F1 24 | F1_24.exe | https://steamdb.info/depot/2488624/ |
| F1 23 | F1_23.exe | https://steamdb.info/app/2108330/config/ |
| F1 22 | F1_22.exe | https://steamdb.info/app/1692250/config/ |
| F1 2021 | F1_2021_dx12.exe | https://steamdb.info/app/1134570/config/ |
| F1 2020 | F1_2020_dx12.exe, F1_2020.exe | https://steamdb.info/app/1080110/config/ |
| DiRT Rally 2.0 | dirtrally2.exe | https://steamdb.info/patchnotes/4603589/ |
| DiRT Rally | drt.exe | https://steamdb.info/app/310560/config/ |
| DiRT 4 | dirt4.exe | https://steamdb.info/app/421020/config/ |
| DIRT 5 | DIRT5.exe | https://steamdb.info/app/1038250/config/ |
| EA WRC | WRC.exe | https://steamdb.info/depot/1849252/subs/ |
| WRC 9 | WRC9.exe | https://steamdb.info/app/1267540/config/ |
| WRC 10 | WRC10.exe | https://steamdb.info/app/1462810/config/ |
| WRC Generations | WRCG.exe | https://steamdb.info/app/1953520/config/ |
| BeamNG | BeamNG.drive.x64.exe | https://steamdb.info/patchnotes/21132048/ |
| iRacing | iRacingSim64DX11.exe | https://support.iracing.com/support/solutions/articles/31000147701-simulator-didn-t-launch-for-unknown-reason |
| rFactor 2 | rFactor2.exe | https://steamdb.info/depot/365961/manifests/ |
| AMS2 | AMS2AVX.exe, AMS2.exe | https://steamdb.info/app/1066890/config/ ; https://steamdb.info/depot/1066891/ |
| RaceRoom | RRRE64.exe | https://steamdb.info/app/211500/config/ |
| CarX Drift Racing Online | Drift Racing Online.exe | https://steamdb.info/app/635260/config/ |
| CarX Drift Racing Online 2 | CarX Drift Racing Online 2.exe | https://steamdb.info/app/1826420/config/ |
| CarX Street | CarX Street.exe | https://steamdb.info/depot/1114151/apps/ |
| GRID Legends | GridLegends.exe | https://steamdb.info/app/1307710/config/ |
| Project CARS 2 | pCARS2.exe | https://steamdb.info/app/378860/config/ |
| Le Mans Ultimate | Le Mans Ultimate.exe | https://steamdb.info/depot/2399421/apps/ |
| NFS Unbound | NeedForSpeedUnbound.exe | https://steamdb.info/depot/1846381/ |
| NFS Heat | NeedForSpeedHeat.exe | https://steamdb.info/depot/1222681/manifests/ |
| NFS Payback | NeedForSpeedPayback.exe | https://steamdb.info/depot/1262581/apps/ |
| NFS 2015 | NFS16.exe | https://steamdb.info/depot/1262541/subs/ |
| NFS Most Wanted 2012 | NFS13.exe | https://steamdb.info/depot/1262561/ |
| NFS Rivals | NFS14.exe, NFS14_x86.exe | https://steamdb.info/depot/1262601/subs/ |
| NFS Hot Pursuit Remastered | NFS11Remastered.exe | https://steamdb.info/patchnotes/6208275/ |
| NFS Hot Pursuit 2010 | NFS11.exe | https://steamdb.info/app/47870/config/ |
| NFS SHIFT | Shift.exe | https://steamdb.info/app/24870/config/ |
| NFS SHIFT 2 | SHIFT2U.exe | https://steamdb.info/app/47920/config/ |

Existing FH4 (`forzahorizon4.exe`) and ETS2 (`eurotrucks2.exe`) are unchanged. Developer rule test: `dotnet run --project tests/Phone/PhoneTests.csproj -c Release -- --game-catalog`. Windows real WPF chooser test: `Pad2Wheel.exe --verify-game-catalog-ui <folder>` (isolated profile; no driver or registry).
