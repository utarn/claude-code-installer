using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeCodeInstaller.Utilities;

/// <summary>
/// UTF-8 and VT100 ANSI color console UI helper with masked secret input and interactive prompts.
/// </summary>
public static class ConsoleUi
{
    private const int StdOutputHandle = -11;
    private const int StdErrorHandle = -12;
    private const uint EnableVirtualTerminalProcessing = 0x0004;
    private const uint CfUnicodeText = 13;

    private const string AnsiReset = "\x1b[0m";
    private const string AnsiBold = "\x1b[1m";
    private const string AnsiDim = "\x1b[2m";
    private const string AnsiCyan = "\x1b[36m";
    private const string AnsiBrightCyan = "\x1b[96m";
    private const string AnsiGreen = "\x1b[92m";
    private const string AnsiYellow = "\x1b[93m";
    private const string AnsiRed = "\x1b[91m";

    private static bool _initialized;
    private static bool _ansiSupported;
    private static readonly Lock InitLock = new();

    /// <summary>
    /// Configures UTF-8 console encoding and enables Windows VT100 ANSI escape sequence processing.
    /// Safe to call multiple times or in redirected/headless test environments.
    /// </summary>
    public static void Initialize()
    {
        lock (InitLock)
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;

            try
            {
                Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            }
            catch (IOException)
            {
                // Output handle unavailable in headless host.
            }

            try
            {
                Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            }
            catch (IOException)
            {
                // Input handle unavailable in headless host.
            }

            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR")))
            {
                _ansiSupported = false;
                return;
            }

            bool outVt = TryEnableVirtualTerminal(StdOutputHandle);
            _ = TryEnableVirtualTerminal(StdErrorHandle);
            _ansiSupported = outVt;
        }
    }

    /// <summary>
    /// Resolves the installer display version from assembly metadata (e.g. stamped from a Git tag during publish).
    /// </summary>
    public static string GetAppVersion()
    {
        Assembly assembly = typeof(ConsoleUi).Assembly;
        string? informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            int plusIndex = informational.IndexOf('+');
            string clean = plusIndex >= 0 ? informational[..plusIndex] : informational;
            if (!string.IsNullOrWhiteSpace(clean))
            {
                return clean.Trim();
            }
        }

        Version? asmVersion = assembly.GetName().Version;
        return asmVersion is not null
            ? $"{asmVersion.Major}.{asmVersion.Minor}.{asmVersion.Build}"
            : "1.0.0";
    }

    /// <summary>
    /// Writes the application header banner.
    /// </summary>
    public static void WriteBanner(string? subtitle = null)
    {
        EnsureInitialized();

        const string border = "================================================================";
        Console.WriteLine();
        Console.WriteLine(Style(border, AnsiBrightCyan));
        Console.WriteLine(Style($"  Claude Code Auto-Installer v{GetAppVersion()}", AnsiBold + AnsiBrightCyan));
        Console.WriteLine(Style("  NEW TECHNOLOGY INFORMATION CO., LTD.", AnsiDim));
        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            Console.WriteLine(Style($"  {subtitle}", AnsiYellow));
        }
        Console.WriteLine(Style(border, AnsiBrightCyan));
        Console.WriteLine();
    }

    /// <summary>
    /// Writes a numbered installation step header.
    /// </summary>
    public static void WriteStep(int step, int total, string title)
    {
        EnsureInitialized();
        Console.WriteLine();
        Console.WriteLine($"{Style($"[{step}/{total}]", AnsiBold + AnsiBrightCyan)} {Style(title, AnsiBold)}");
        Console.WriteLine(Style(new string('-', Math.Min(64, title.Length + 10)), AnsiDim));
    }

    /// <summary>
    /// Writes an informational status line.
    /// </summary>
    public static void WriteInfo(string message)
    {
        EnsureInitialized();
        Console.WriteLine($"  {Style("[INFO]", AnsiCyan)} {message}");
    }

    /// <summary>
    /// Writes a success status line.
    /// </summary>
    public static void WriteSuccess(string message)
    {
        EnsureInitialized();
        Console.WriteLine($"  {Style("[OK]", AnsiGreen)}   {message}");
    }

    /// <summary>
    /// Writes a warning status line.
    /// </summary>
    public static void WriteWarning(string message)
    {
        EnsureInitialized();
        Console.WriteLine($"  {Style("[WARN]", AnsiYellow)} {message}");
    }

    /// <summary>
    /// Writes an error status line to standard error.
    /// </summary>
    public static void WriteError(string message)
    {
        EnsureInitialized();
        Console.Error.WriteLine($"  {Style("[ERR]", AnsiRed)}  {message}");
    }

    /// <summary>
    /// Writes an aligned key-value configuration summary line.
    /// </summary>
    public static void WriteKeyValue(string key, string? value, int keyWidth = 28)
    {
        EnsureInitialized();
        string paddedKey = (key ?? string.Empty).PadRight(keyWidth);
        string displayValue = string.IsNullOrEmpty(value) ? "(empty)" : value;
        Console.WriteLine($"  {Style(paddedKey, AnsiDim)} : {displayValue}");
    }

    /// <summary>
    /// Masks a secret token for safe console display, preserving only short prefix/suffix hints on long secrets.
    /// </summary>
    public static string MaskSecret(string? secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            return string.Empty;
        }

        string trimmed = secret.Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        if (trimmed.Length < 12)
        {
            return new string('*', Math.Max(4, trimmed.Length));
        }

        return $"{trimmed[..4]}********{trimmed[^4..]}";
    }

    /// <summary>
    /// Prompts for the Anthropic authentication token with <c>*</c> masking, supporting Backspace,
    /// Escape (clear line), Ctrl+C cancellation, pasted text, Enter to retain <paramref name="existingToken"/>
    /// when non-empty, unattended mode, and <see cref="Console.IsInputRedirected"/> fallback.
    /// </summary>
    public static string PromptApiKey(string? existingToken, bool unattended = false) =>
        PromptSecret("Anthropic Auth Token", existingToken, unattended, allowEmpty: false, allowEmptyHint: null);

    /// <summary>
    /// Prompts for any masked secret value (e.g. an OpenRouter API key) using the same editing keys
    /// and terminal fallbacks as <see cref="PromptApiKey"/>.
    /// </summary>
    public static string PromptSecret(
        string label,
        string? existingToken,
        bool unattended = false,
        bool allowEmpty = false,
        string? allowEmptyHint = null)
    {
        EnsureInitialized();
        ArgumentException.ThrowIfNullOrWhiteSpace(label);

        string existing = existingToken?.Trim() ?? string.Empty;

        if (unattended)
        {
            if (string.IsNullOrEmpty(existing) && !allowEmpty)
            {
                WriteWarning("No API token provided in unattended mode.");
            }
            return existing;
        }

        if (Console.IsInputRedirected)
        {
            WriteSecretPromptLabel(label, existing, allowEmpty, allowEmptyHint);
            string? redirectedLine = Console.ReadLine();
            Console.WriteLine();

            string trimmedLine = redirectedLine?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(trimmedLine))
            {
                return trimmedLine;
            }

            return existing;
        }

        bool previousTreatCtrlC = false;
        bool restoredCtrlC = false;

        try
        {
            try
            {
                previousTreatCtrlC = Console.TreatControlCAsInput;
                Console.TreatControlCAsInput = true;
                restoredCtrlC = true;
            }
            catch (IOException)
            {
                // Ignore if console mode cannot be modified.
            }

            var buffer = new StringBuilder();

            while (true)
            {
                buffer.Clear();
                WriteSecretPromptLabel(label, existing, allowEmpty, allowEmptyHint);

                while (true)
                {
                    ConsoleKeyInfo keyInfo = Console.ReadKey(intercept: true);

                    // Ctrl+C cancellation
                    if ((keyInfo.Modifiers & ConsoleModifiers.Control) != 0 && keyInfo.Key == ConsoleKey.C)
                    {
                        Console.WriteLine();
                        throw new OperationCanceledException($"{label} prompt cancelled by user (Ctrl+C).");
                    }

                    // Enter submits or retains non-empty existingToken
                    if (keyInfo.Key == ConsoleKey.Enter)
                    {
                        Console.WriteLine();
                        string entered = buffer.ToString().Trim();
                        if (!string.IsNullOrEmpty(entered))
                        {
                            return entered;
                        }

                        if (!string.IsNullOrEmpty(existing))
                        {
                            return existing;
                        }

                        if (allowEmpty)
                        {
                            return string.Empty;
                        }

                        WriteWarning($"{label} cannot be empty. Enter your token or press Ctrl+C to cancel.");
                        break;
                    }

                    // Backspace deletes last character
                    if (keyInfo.Key == ConsoleKey.Backspace)
                    {
                        if (buffer.Length > 0)
                        {
                            buffer.Length--;
                            Console.Write("\b \b");
                        }
                        continue;
                    }

                    // Escape clears current input buffer
                    if (keyInfo.Key == ConsoleKey.Escape)
                    {
                        while (buffer.Length > 0)
                        {
                            buffer.Length--;
                            Console.Write("\b \b");
                        }
                        continue;
                    }

                    // Ctrl+V clipboard fallback for legacy conhost when terminal does not inject keystrokes
                    if ((keyInfo.Modifiers & ConsoleModifiers.Control) != 0 &&
                        keyInfo.Key == ConsoleKey.V &&
                        !Console.KeyAvailable)
                    {
                        string? clipboardText = TryReadClipboardText();
                        if (!string.IsNullOrEmpty(clipboardText))
                        {
                            AppendPastedCharacters(buffer, clipboardText);
                        }
                        continue;
                    }

                    // Printable character (single keypress or terminal paste burst)
                    if (!char.IsControl(keyInfo.KeyChar))
                    {
                        buffer.Append(keyInfo.KeyChar);
                        Console.Write('*');
                    }
                }
            }
        }
        finally
        {
            if (restoredCtrlC)
            {
                try
                {
                    Console.TreatControlCAsInput = previousTreatCtrlC;
                }
                catch (IOException)
                {
                    // Ignore restore error.
                }
            }
        }
    }

    /// <summary>
    /// Waits for a keypress before closing the console window when running interactively.
    /// </summary>
    public static void PauseIfInteractive(bool unattended)
    {
        if (unattended || Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            return;
        }

        EnsureInitialized();
        Console.WriteLine();
        Console.Write(Style("  Press any key to exit...", AnsiDim));
        try
        {
            _ = Console.ReadKey(intercept: true);
            Console.WriteLine();
        }
        catch (InvalidOperationException)
        {
            // Ignore when console input stream is unavailable.
        }
    }

    private static void WriteSecretPromptLabel(string label, string existing, bool allowEmpty, string? allowEmptyHint)
    {
        if (!string.IsNullOrEmpty(existing))
        {
            Console.Write($"  {Style("?", AnsiBrightCyan)} Enter {label} [{MaskSecret(existing)}, Enter to keep]: ");
        }
        else if (allowEmpty && !string.IsNullOrWhiteSpace(allowEmptyHint))
        {
            Console.Write($"  {Style("?", AnsiBrightCyan)} Enter {label} ({allowEmptyHint}): ");
        }
        else
        {
            Console.Write($"  {Style("?", AnsiBrightCyan)} Enter {label}: ");
        }
    }

    private static void AppendPastedCharacters(StringBuilder buffer, string text)
    {
        int added = 0;
        foreach (char c in text)
        {
            if (!char.IsControl(c))
            {
                buffer.Append(c);
                added++;
            }
        }

        if (added > 0)
        {
            Console.Write(new string('*', added));
        }
    }

    private static string Style(string text, string ansiPrefix)
    {
        if (!_ansiSupported || Console.IsOutputRedirected)
        {
            return text;
        }

        return $"{ansiPrefix}{text}{AnsiReset}";
    }

    private static void EnsureInitialized()
    {
        if (!_initialized)
        {
            Initialize();
        }
    }

    private static bool TryEnableVirtualTerminal(int stdHandleId)
    {
        try
        {
            nint handle = GetStdHandle(stdHandleId);
            if (handle == nint.Zero || handle == -1)
            {
                return false;
            }

            if (!GetConsoleMode(handle, out uint mode))
            {
                return false;
            }

            if ((mode & EnableVirtualTerminalProcessing) != 0)
            {
                return true;
            }

            return SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
        }
        catch
        {
            return false;
        }
    }

    private static string? TryReadClipboardText()
    {
        if (!OpenClipboard(nint.Zero))
        {
            return null;
        }

        try
        {
            nint hData = GetClipboardData(CfUnicodeText);
            if (hData == nint.Zero)
            {
                return null;
            }

            nint ptr = GlobalLock(hData);
            if (ptr == nint.Zero)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStringUni(ptr);
            }
            finally
            {
                _ = GlobalUnlock(hData);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            _ = CloseClipboard();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int nStdHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(nint hConsoleHandle, out uint lpMode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(nint hConsoleHandle, uint dwMode);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetClipboardData(uint uFormat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint hMem);
}
