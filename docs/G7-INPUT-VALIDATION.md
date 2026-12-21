# G7 Pro 2.4G input candidate validation (internal)

The two independent input paths must both work. The old Windows 11 baseline
found four XInput slots disconnected on a normal GameSir G7 Pro (3537:109C),
before the GIP motion service was called. This does not say that Desktop
GameInput already works on that machine.

- Original XInput remains the first path and retains its multiple-device and
  pinned-slot checks. The candidate tries GameInput v3 only after zero slots
  on the G7 2.4G setup, and only when Windows sees the exact 3537:109C target.
- Discovery subscribes to official GameInput v3 Gamepad and Controller kinds
  (axis, button and switch notifications). A broader notification is not an
  eligible input backend. Source metadata must still advertise Gamepad, Windows
  must prove the exact 109C parent and dc1 binding, and normal controls must
  come from a successful typed Gamepad reading on the bound handle. New
  package fixtures exercise the real registration mask and refuse Controller-
  only metadata, mismatched products, and mismatched USB roots. No Raw reports
  or generic axes are read, and the background focus policy remains unchanged.
  Input diagnostics distinguish no connected-device notification from a valid
  candidate rejected by physical topology/driver proof. Only fixed reason
  labels and aggregate timing counters are recorded, no device identifiers.
- An installed Microsoft GameInput runtime must expose v3. The app makes no
  installation, download, registration, or profile change. Discovery holds
  a cancellable one-second observation window for asynchronous PnP callbacks;
  success is decided only after stopping notifications. A delayed first
  callback, no callback, second candidate, or unplug are tested separately.
  See [Microsoft's v3 callback requirements][callbacks] and its earlier
  [v2 PnP enumeration report][enumeration]. The tester's exact cause is not
  proven. Older/missing or
  unavailable GameInput fails closed. We do not load a DLL from the ZIP, the
  working directory or a third-party location.
- The alternate API must identify the same 109C that the existing GIP worker
  opens. It does not accept a display name, friendly Xbox child, 6701 HID
  mode or a synthetic trigger from a combined axis. Local equality tokens are
  not logged or included in diagnostics.
- The 109C family evidence is [SDL's device table][sdl] plus the [independent
  Windows GameInput and GIP capture][windows]. The older White 1004 REV_0147
  also has [external protocol evidence][linux]; this is not a Windows
  physical motion pass. The externally reported 109B wired candidate is
  deliberately not added.
- GameInput ABI: [Microsoft v3 header][abi], [Microsoft published installed
  runtime loader][loader] and [Microsoft runtime FAQ][faq]. The app uses
  normal GameInput APIs for standard user input, no firmware commands.

Run `dotnet run --project tests/Phone -- --g7-input`. This covers the exact
109C inventory, unrelated and overlapping devices, independent analog
controls, normal button map, invalid/neutral samples, and binding identity.
It does not prove the native API is available to the affected Windows build.

Internal physical gate (no more tester chores): use an ordinary 109C
receiver on Windows 11, verify both old XInput and GameInput availability,
capture independent and simultaneous LT/RT, basic buttons, and first valid
GIP turn. With vJoy and a foreground allowed game, verify neutral on
disconnect, mode switch, and loss of either source, no binding to another
pad, no rumble sent to an unrelated slot. Verify existing known White G7 Pro
still works in the prior setup.

[sdl]: https://github.com/libsdl-org/SDL/blob/main/src/joystick/controller_list.h
[windows]: https://github.com/iStarTAC/PadForge-G7Pro-SDL-Launcher#hardware-tested-path
[linux]: https://lore.kernel.org/all/20261212195403.150776-1-ckkomis@gmail.com/
[abi]: https://github.com/microsoftconnect/GameInput/blob/main/include/v3/GameInput.h
[loader]: https://github.com/microsoftconnect/GameInput/blob/main/releases/v3.5.283/lib/GameInput.cpp
[faq]: https://learn.microsoft.com/en-us/gaming/gdk/docs/features/common/input/overviews/input-faq

[enumeration]: https://github.com/microsoftconnect/GameInput/issues/7
[callbacks]: https://learn.microsoft.com/en-us/gaming/gdk/docs/features/common/input/advanced/input-callbacks
