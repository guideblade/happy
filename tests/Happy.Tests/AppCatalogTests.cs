using System.Net.Http;

namespace Happy.Tests;

internal static partial class Tests
{
    private static void TestAppCatalog()
    {
        var editor = new AppEntry(
            @"C:\Apps\Studio\edit.exe",
            "Studio Photo Editor",
            "Start menu",
            true,
            "Studio",
            "Example"
        );
        var worker = new AppEntry(
            @"C:\Apps\Studio\bin\worker.exe",
            "Photo Worker",
            "",
            true,
            "Studio",
            "Example"
        );
        var clone = editor with { File = @"C:\Apps\StudioBeta\edit.exe", Running = false };
        var other = worker with
        {
            File = @"C:\Apps\Studio\unrelated.exe",
            Company = "Other",
            Product = "Other",
        };
        var shared = worker with { File = @"C:\Apps\Studio\msedgewebview2.exe" };
        AppEntry[] apps = [editor, worker, clone, other, shared];
        Expect(AppEntry.Search(apps, "stu pho").First() == editor, "app search by name");
        Expect(AppEntry.Search(apps, "SPE").First() == editor, "app search by initials");
        Expect(AppEntry.Search(apps, "stphot").First() == editor, "fuzzy app name");
        Expect(
            AppEntry.Search(apps, "EDIT.EXE").SequenceEqual(new[] { editor, clone }),
            "same name distinct paths"
        );
        Expect(AppEntry.Search(apps, "beta").Single() == clone, "distinguish installation folders");
        Expect(AppEntry.Search(apps, "missing").Count() == 0, "no guessing unknown app");
        Expect(AppCatalog.Related(editor, worker), "nearby publisher match");
        foreach (var unrelated in new[] { editor, clone, other, shared })
            Expect(
                !AppCatalog.Related(editor, unrelated),
                "ignore unrelated or shared executables"
            );
        Expect(
            !AppCatalog.Local(@"\\server\files\program.exe")
                && !AppCatalog.Local(@"\\?\C:\program.exe")
                && !AppCatalog.Local(@"..\program.exe"),
            "exclude network or relative paths"
        );
        Expect(
            AppCatalog.StartFile("--processStart \"Chat.exe\"") == "Chat.exe",
            "Squirrel app name"
        );
        Expect(
            AppCatalog.StartFile(@"--processStart ..\tool.exe") == null
                && AppCatalog.StartFile("--run file.exe") == null,
            "reject shortcut commands"
        );
        Policy selection = new() { Rules = [new Rule("App", editor.File, "Direct").Clean()] };
        Expect(selection.Lookup(worker.File, "") == "Block", "no implicit helpers");
        selection.Rules.Add(new Rule("App", worker.File, "Direct").Clean());
        selection.Validate();
        Expect(
            selection.Lookup(worker.File.ToUpperInvariant(), "") == "Direct"
                && selection.Lookup(editor.File, "") == "Direct",
            "multiple explicit executable paths"
        );
        Expect(
            selection.Lookup(clone.File, "") == "Block"
                && selection.Lookup(shared.File, "") == "Block",
            "path boundary for Direct"
        );
        selection.Rules.Add(new Rule("App", editor.File.ToLowerInvariant(), "Block"));
        Fails(selection.Validate, "conflicting app paths");
    }
}
