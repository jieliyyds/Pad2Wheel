namespace Kp40Mapped.Trial;

internal sealed record InputEnvelope(long Sequence,long Generation,ReadResult Read);
// One producer; immutable envelope, read by the independent output worker.
// Identity failures immediately advance the safety epoch, before any stale
// previous successful envelope could be used again.
internal sealed class InputMailbox(InputInvalidation invalidation)
{
    private Identity? identity;
    private InputEnvelope? latest;
    private string failure="";
    private long sequence;
    internal InputEnvelope? Latest=>Volatile.Read(ref latest);
    internal string Failure=>Volatile.Read(ref failure);
    internal bool Publish(ReadResult read,long generation,Action<string> stop)
    {
        if(generation!=invalidation.Generation)return false;
        if(read.Sample is not Snapshot sample||!sample.Identity.Valid||
            identity.HasValue&&identity.Value!=sample.Identity)
        {
            string why=read.Sample.HasValue?"输入槽或真实根/接口发生变化。":
                string.IsNullOrWhiteSpace(read.Failure)?"Windows输入身份或槽失效。":read.Failure;
            Volatile.Write(ref failure,why);
            invalidation.Signal();
            stop(why);return false;
        }
        identity=sample.Identity;
        if(generation!=invalidation.Generation)return false;
        Volatile.Write(ref latest,new(++sequence,generation,read));return true;
    }
    internal TrialSendResult Check(VirtualDemand demand,Identity selected,long now)
    {
        InputEnvelope? packet=Latest;
        if(!demand.Eligible||packet==null||packet.Generation!=invalidation.Generation||
            packet.Read.Sample is not Snapshot sample||sample.Identity!=selected||
            sample.At<demand.HostAt||now<sample.At||now-sample.At>100||now<demand.HostAt||now-demand.HostAt>100)
            return TrialSendResult.Failed;
        return sample.At==demand.HostAt?TrialSendResult.Sent:TrialSendResult.Superseded;
    }
    internal bool Allows(VirtualDemand demand,Identity selected,long now)=>Check(demand,selected,now)==TrialSendResult.Sent;
}
