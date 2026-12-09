using G7Probe;

namespace G7Pro;

internal sealed class DesktopVJoy(Func<IntPtr> load)
{
    internal static readonly DesktopVJoy Instance = new(VJoy.LoadVerifiedLibrary);
    private readonly object sync = new();
    private IntPtr module;

    // vJoy 2.2.2 keeps a device-notification thread in this module even after device release.
    // The desktop process owns one module reference until exit. Each session still releases device 1.
    internal IntPtr Module
    {
        get
        {
            lock (sync)
            {
                if (module == IntPtr.Zero) module = load();
                return module;
            }
        }
    }

    internal VJoy Open(bool claim) => new(claim, Module);
}
