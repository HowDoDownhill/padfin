using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Godot;

namespace Padfin;

/// <summary>
/// Encrypts sign-ins before they are written to the settings file. On Windows the key belongs to
/// the Windows account, so a copy of the file is useless to another person or on another PC. Linux
/// has no store that every desktop and Steam Deck's Game Mode share, so there the text is kept as
/// it is and the file is readable by its owner only.
/// </summary>
public static class Secrets
{
    private const string Prefix = "dpapi:";
    private const int NoPrompts = 1;

    public static bool Available => OperatingSystem.IsWindows();

    public static bool IsProtected(string stored) => stored.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Protect(string text)
    {
        if (string.IsNullOrEmpty(text) || !Available) { return text ?? ""; }
        try { return Prefix + Convert.ToBase64String(Transform(Encoding.UTF8.GetBytes(text), true)); }
        catch (Win32Exception e)
        {
            // Staying signed in matters more than failing here, so the text is kept as it was.
            GD.PrintErr("Sign-in could not be encrypted: ", e.Message);
            return text;
        }
    }

    /// <summary>The original text. Empty when it was encrypted by another Windows account, which asks for a new sign-in.</summary>
    public static string Reveal(string stored)
    {
        if (!IsProtected(stored)) { return stored; }
        if (!Available) { return ""; }
        try { return Encoding.UTF8.GetString(Transform(Convert.FromBase64String(stored[Prefix.Length..]), false)); }
        catch (Exception e) when (e is Win32Exception or FormatException)
        {
            GD.PrintErr("A saved sign-in could not be read on this Windows account.");
            return "";
        }
    }

    private static byte[] Transform(byte[] data, bool protect)
    {
        var input = new Blob { Size = data.Length, Data = Marshal.AllocHGlobal(Math.Max(1, data.Length)) };
        var output = new Blob();
        try
        {
            Marshal.Copy(data, 0, input.Data, data.Length);
            var done = protect
                ? CryptProtectData(ref input, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, NoPrompts, ref output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, NoPrompts, ref output);
            if (!done) { throw new Win32Exception(Marshal.GetLastWin32Error()); }
            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(input.Data);
            if (output.Data != IntPtr.Zero) { LocalFree(output.Data); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref Blob input, string description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, IntPtr entropy, IntPtr reserved, IntPtr prompt, int flags, ref Blob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
