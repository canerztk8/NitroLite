using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NitroLite.Core;
using Xunit;

namespace NitroLite.Tests;

/// <summary>
/// The trimmed release package dies with an access violation the first time C# <c>dynamic</c> touches a COM object, and
/// an untrimmed test run does not show it. So the late-bound replacement is driven against the real servers here, and
/// the keyword is kept out of the Windows code.
/// </summary>
public class ComLateBindingTests
{
    private const string Exe = @"C:\Program Files\NitroLite\NitroLite.exe";

    [Fact]
    public void TheComDefinition_CarriesTheSameSettingsAsTheXmlTemplate()
    {
        // Builds a definition in memory. Nothing is registered.
        var service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        ComLateBinding.Call(service, "Connect");
        var sid = ElevatedStartupService.CurrentUserSid()!;

        var definition = ElevatedStartupService.BuildComDefinition(service, Exe, "--autostart --minimized", sid);
        var com = Leaves((string)ComLateBinding.Get(definition, "XmlText"));
        var template = Leaves(ElevatedStartupService.BuildTaskXml(Exe, "--autostart --minimized", sid));

        template.Remove("RegistrationInfo/URI"); // Written by the registration itself.
        Assert.NotEmpty(template);
        foreach (var (name, value) in template)
        {
            Assert.True(com.TryGetValue(name, out var actual), name);
            Assert.Equal(value.Trim('"'), actual);
        }
    }

    [Fact]
    public void TheShortcut_PointsAtTheInstalledCopy()
    {
        var folder = Directory.CreateTempSubdirectory("nitrolite_lnk_").FullName;
        try
        {
            var path = Path.Combine(folder, ProgramFilesInstaller.ShortcutName);
            var target = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;

            // A shortcut of the same name is already there, pointing elsewhere with arguments of its own.
            var old = ComLateBinding.Call(shell, "CreateShortcut", path)!;
            ComLateBinding.Set(old, "TargetPath", Path.Combine(Environment.SystemDirectory, "cmd.exe"));
            ComLateBinding.Set(old, "Arguments", "--old");
            ComLateBinding.Call(old, "Save");

            ProgramFilesInstaller.WriteShortcut(path, target);

            var link = ComLateBinding.Call(shell, "CreateShortcut", path)!;
            Assert.Equal(target, (string)ComLateBinding.Get(link, "TargetPath"), ignoreCase: true);
            Assert.Equal("", (string)ComLateBinding.Get(link, "Arguments"));
            Assert.Equal(Environment.SystemDirectory, (string)ComLateBinding.Get(link, "WorkingDirectory"), ignoreCase: true);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void TheWindowsCode_DoesNotUseTheDynamicKeyword()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "NitroLite.Windows"));
        var declaration = new Regex(@"^(?!\s*(//|\*)).*(\(dynamic\)|\bdynamic\s+\w+\s*(=|;|,|\)))");

        var hits = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
            .SelectMany(f => File.ReadLines(f)
                .Where(l => declaration.IsMatch(Regex.Replace(l, "\"(\\\\.|[^\"\\\\])*\"", "\"\""))) // Not the word inside a text.
                .Select(l => Path.GetFileName(f) + ": " + l.Trim()))
            .ToList();

        Assert.Empty(hits);
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;

    private static Dictionary<string, string> Leaves(string xml)
    {
        var root = XElement.Parse(xml[xml.IndexOf("<Task", StringComparison.Ordinal)..]);
        return root.Descendants().Where(e => !e.HasElements).ToDictionary(
            e => string.Join('/', e.AncestorsAndSelf().Reverse().Skip(1).Select(a => a.Name.LocalName)), e => e.Value);
    }
}
