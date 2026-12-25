# FH5 player steering candidate (experimental, not a stock Xbox preset)

## Evidence / edition boundaries
- Official Forza support, [FH5 wheel input on Steam](https://support.forza.net/hc/en-us/articles/4409461535251-FH5-Wheel-input-on-Steam), documents changing the installed mapping ZIP. We never modify this archive in the player layout candidate.
- [MOZA's official FH4/5 configuration guide](https://support.mozaracing.com/en/support/solutions/articles/70000625636-forza-horizon-4-5-ffb-configuration) covers Steam and Microsoft Store PC installation paths. In-game Wheel / Layout may show an invalid config until keyboard direction keys choose a custom layout and all mandatory inputs are mapped. This is not proof every vJoy configuration works.
- [Granite Devices Simucube community, April 2023 posts 75/77](https://community.granitedevices.com/t/forza-and-simucube-2/3948?page=4): an actual FH5 Steam player describes the local appid 1551360 remote numeric folder's InputTranslationManager.Profiles and Version=3 RawGameControllerInputMappingProfile / Context Version=3 INPUTCONTEXT_RACING / Value INPUTCMD_STEERING / InputCmdLow with a decimal VID/PID and Axis Index. Steam Cloud disabled was part of their local-file observation. No assumption that Steam and Xbox App use identical player files.
- The underscore file-name variant is a known clue, not independently validated for FH5. A copied Profiles file is considered only when the strict player wheel schema matches; Xbox App actual player layout path and loading are unconfirmed. No WGS, LastUsedProfile, installation ZIP or cross-platform override. FH4 numeric actions and installed direct-Value templates are intentionally rejected.

## Candidate
1. Select the actual Steam or Xbox App edition on the existing game page.
2. From `转向候选与备份…`, select a real saved wheel Profiles file. Steam searches a bounded set of known user/app/remote paths, including a numeric child directory.
3. Only unique custom wheel layout slots 1–5 already using the vJoy device (VID 1234, PID BEAD) and named, nested v3 steering binding are eligible. If vJoy X is already in use by another racing action, if the slot is ambiguous, if the steering is already X, or if the existing structure is unknown, no candidate is generated.
4. Preview the old axis index and new index 0. Export a separate ZIP: byte-exact original under original/, corresponding candidate under candidate/, instructions. No source path, external transmission or automatic overwrite. Other existing bindings are preserved semantically and the candidate is reparsed. Export is exclusively for the player's private local use; not part of community sharing.
5. The candidate is not proof of native Xbox layout restoration, game acceptance or FFB. It does not invent any input or stock action; it cannot solve missing Wheel tab or missing mandatory bindings. Actual same-edition in-game verification remains necessary. If testing manually, close game, keep local original, avoid cloud overwrite conflicts and restore original on failure.

No trustworthy full untouched native Xbox action mapping for FH5 has been found. A classic preset would require a user's game-owned default Xbox layout AND proof that the wheel layout can preserve its mapping, or a verified complete wheel equivalent. Do not infer it from FH4 or another release.

The diagnostic still reports structural evidence separately from actual vJoy output/game recognition; named FH5 and numeric FM2023 bindings remain distinct.
