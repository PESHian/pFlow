using System.Runtime.InteropServices;

namespace PFlow.Core;

public static class TextServiceHashes
{
    public const string Arm64 = "7786aabb7f16c2bbadd4fa9695f17fe9dcdfd0a55f75afa828b854a882e993d5";
    public const string X64 = "7cb31efcc194edf667c22556f102564ed44446f75d9d825b7191a5e87160abec";
    public const string X86 = "f5d120c8ff4b26a734e0ffa31094c2a15e3831b7a6ce34fd7db08236f510dcdb";

    public static string? ExpectedFor(Architecture arch) => arch switch {
        Architecture.Arm64 => Arm64,
        Architecture.X64 => X64,
        Architecture.X86 => X86,
        _ => null
    };

    public static string? ExpectedForCurrentProcess() => ExpectedFor(RuntimeInformation.ProcessArchitecture);
}
