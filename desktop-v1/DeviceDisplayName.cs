namespace G7Pro;

// Names are presentation only: never associate a different interface or
// use the visible text as the source of a routing ticket.
internal static class DeviceDisplayName
{
    internal static string XInput(int slot) => $"XInput 手柄 · 槽位 {slot + 1}";

    internal static string Hid(string product, int index, bool repeated = false) => string.IsNullOrWhiteSpace(product)
        ? $"游戏 HID · 输入 {index}" : repeated ? $"{product} · 输入 {index}" : product;

    internal static string CleanHidProduct(string product)
    {
        if (string.IsNullOrWhiteSpace(product)) return null;
        product = product.Trim();
        if (product.Length > 72 || !product.Any(char.IsLetter) ||
            product.Any(c => !(char.IsLetterOrDigit(c) || c == ' ' || " _-.+()（）·®™／/×".Contains(c))) ||
            new[] { "VID_", "PID_", "USB/", "HID/", "S/N", "Serial Number" }.Any(s =>
                product.Contains(s, StringComparison.OrdinalIgnoreCase)))
            return null;
        return product;
    }
}
