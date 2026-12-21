using System.Diagnostics;
using System.Globalization;
using System.Security.Principal;

namespace G7Pro;

// Desktop UI/profile ownership is separate from the wheel's machine-wide service
// lock. Use the Windows user SID, not an EXE location or portable folder.
internal sealed class NormalInstance : IDisposable
{
    internal const string AlreadyRunning = "Pad2Wheel 已在运行，请使用现有窗口。";
    private readonly string prefix;
    private Mutex guard;
    private bool held;
    private EventWaitHandle transfer, accepted;

    internal NormalInstance(string fixture = null)
    {
        using var identity = WindowsIdentity.GetCurrent();
        prefix = @"Global\OpenBot.Pad2Wheel.Normal." + identity.User.Value +
            (fixture == null ? "" : ".Fixture." + Guid.ParseExact(fixture,"N").ToString("N"));
    }

    internal bool Acquire(string ticket = null, bool allowTransfer = false, int waitMs = 12000)
    {
        try
        {
            guard = new Mutex(false,prefix);
            if (ticket == null) return held = Take(0);
            // A handoff child must have a live consenting owner of the same
            // executable/session/user, even if it could take a lock by itself.
            // Only after the child accepts does the owner start closing.
            return allowTransfer && ValidateTransfer(ticket) && (held = Take(waitMs));
        }
        catch (UnauthorizedAccessException) { return false; }
    }

    private bool Take(int ms)
    {
        try { return guard.WaitOne(ms); }
        catch (AbandonedMutexException) { return true; }
    }

    internal string PrepareTransfer()
    {
        if (!held) throw new InvalidOperationException("此窗口未持有 Pad2Wheel 的运行权。");
        CancelTransfer();
        string ticket = Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "." + Guid.NewGuid().ToString("N");
        try
        {
            string offer = prefix + ".Transfer." + ticket;
            accepted = new EventWaitHandle(false,EventResetMode.ManualReset,offer + ".Ready",out bool newAck);
            transfer = new EventWaitHandle(true,EventResetMode.AutoReset,offer,out bool newOffer);
            if (!newAck || !newOffer) throw new InvalidOperationException("无法安全交接当前窗口。");
            return ticket;
        }
        catch { CancelTransfer(); throw; }
    }

    private bool ValidateTransfer(string ticket)
    {
        if (ticket == null || ticket.Length > 48 || ticket.Split('.') is not [var process,var nonce] ||
            !int.TryParse(process,NumberStyles.None,CultureInfo.InvariantCulture,out var pid) || pid <= 0 ||
            !Guid.TryParseExact(nonce,"N",out _)) return false;
        try
        {
            using var owner = Process.GetProcessById(pid);
            using var current = Process.GetCurrentProcess();
            if (owner.SessionId != current.SessionId ||
                !string.Equals(owner.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))
                return false;
            string offer = prefix + ".Transfer." + ticket;
            if (!EventWaitHandle.TryOpenExisting(offer,out var proof)) return false;
            using (proof)
            {
                if (!EventWaitHandle.TryOpenExisting(offer + ".Ready",out var ack)) return false;
                using (ack) return proof.WaitOne(0) && ack.Set();
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return false; }
    }

    internal bool AwaitTransferAcceptance(int waitMs = 4000) => accepted?.WaitOne(waitMs) == true;

    internal void CancelTransfer()
    {
        transfer?.Dispose();
        accepted?.Dispose();
        transfer = accepted = null;
    }

    public void Dispose()
    {
        if (held) { held = false; guard.ReleaseMutex(); }
        CancelTransfer();
        guard?.Dispose();
        guard = null;
    }
}
