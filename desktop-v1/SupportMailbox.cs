namespace G7Pro;

// Deliberately absent from public validation builds. Never infer an address from a report or player input.
internal static class SupportMailbox
{
    internal const string Recipient = "abu20@dotmail.com";
    internal static System.Uri Compose(string fixedRecipient)
    {
        if(string.IsNullOrEmpty(fixedRecipient) || !System.Text.RegularExpressions.Regex.IsMatch(fixedRecipient,
            @"\A[a-z0-9][a-z0-9.]{0,31}@[a-z0-9][a-z0-9.]{0,62}\.[a-z]{2,16}\z",System.Text.RegularExpressions.RegexOptions.CultureInvariant))
            return null;
        return new System.Uri("mailto:"+fixedRecipient+"?subject="+System.Uri.EscapeDataString("Pad2Wheel 反馈"));
    }
}
