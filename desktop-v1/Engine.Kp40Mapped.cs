namespace G7Pro;

// Historical telemetry types are retained for old local diagnostic receipts.
// There is no mapped reader, driver worker, acquisition or output route.
internal sealed partial class Engine
{
    internal void InvalidateMapped(Kp40Mapped.Kp40InputFault why) { }
}
