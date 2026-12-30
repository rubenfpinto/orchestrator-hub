using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Orchestrator.Contracts;
using Orchestrator.Runner.Workspace;

namespace Orchestrator.Tests;

/// <summary>Os ficheiros de um projecto, só para ler, com um repositório git temporário.</summary>
public sealed class ProjectFilesTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("orchestrator-files-").FullName;
    private string Repo => Path.Combine(_root, "repo");
    private ProjectFiles.Place Main => new(Repo, null);

    public ProjectFilesTests()
    {
        Directory.CreateDirectory(Repo);
        Git(Repo, "init", "-b", "main");
        Write(".gitignore", "ignored/\n*.log\n");
        Write("a.txt", "one\ntwo\nthree\n");
        Write("src/ação [1].ts", "old\n");
        Write("src/gone.txt", "bye\n");
        Write(".env", "PASSWORD=committed\n");
        Write(".env.example", "PASSWORD=\n");
    }

    public void Dispose()
    {
        // O git marca os objectos como só de leitura.
        foreach (var file in new DirectoryInfo(Path.Combine(Repo, ".git")).EnumerateFiles("*", SearchOption.AllDirectories)) file.Attributes = FileAttributes.Normal;
        if (Directory.Exists(Path.Combine(Repo, "link"))) Directory.Delete(Path.Combine(Repo, "link"));
        Directory.Delete(_root, true);
    }

    private void Write(string path, string text)
    {
        var file = Path.Combine(Repo, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }

    private static void Git(string folder, params string[] arguments)
    {
        using var git = Process.Start(new ProcessStartInfo("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "core.autocrlf=false", .. arguments])
            { WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true })!;
        var error = git.StandardError.ReadToEndAsync();
        git.StandardOutput.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, error.Result);
    }

    private void Commit()
    {
        Git(Repo, "add", "-A");
        Git(Repo, "commit", "-m", "Work");
    }

    private static async Task Refused(string code, Func<Task> action) => Assert.Equal(code, (await Assert.ThrowsAsync<CommandException>(action)).Code);

    [Fact]
    public async Task Changes_show_the_lines_and_hide_secrets()
    {
        // Antes do primeiro commit, tudo é novo.
        Assert.Equal([".env.example", ".gitignore", "a.txt", "src/ação [1].ts", "src/gone.txt"], (await ProjectFiles.Changes(Main)).Files.Select(f => f.Path));
        Commit();
        Assert.Empty((await ProjectFiles.Changes(Main)).Files);

        Write("a.txt", "one\n2\nthree\nfour\n");
        Write("src/ação [1].ts", "new\n");
        Write(".env", "PASSWORD=changed\n");
        Write("fresh.txt", "x\ny\n");
        Write("ignored/x.txt", "hidden");
        File.Delete(Path.Combine(Repo, "src/gone.txt"));
        File.WriteAllBytes(Path.Combine(Repo, "image.bin"), [1, 0, 2]);
        var changes = await ProjectFiles.Changes(Main);
        Assert.Equal([
            new("a.txt", FileChange.Modified, 2, 1), new("fresh.txt", FileChange.Added, null, null), new("image.bin", FileChange.Added, null, null),
            new("src/ação [1].ts", FileChange.Modified, 1, 1), new ChangedFile("src/gone.txt", FileChange.Deleted, 0, 1)], changes.Files);
        Assert.Equal(("main", null, 1), (changes.Branch, changes.Base, changes.Hidden));

        async Task<string?> Diff(string path) => (await ProjectFiles.Difference(Main, path)).Text;
        var lines = (await Diff("a.txt"))!;
        Assert.StartsWith("@@", lines);
        Assert.Contains("\n-two\n+2\n", lines);
        Assert.Contains("-old\n+new", await Diff("src/ação [1].ts"));
        Assert.Contains("-bye", await Diff("src/gone.txt"));
        Assert.Equal("+x\n+y\n", await Diff("fresh.txt"));
        Assert.Equal(FileProblem.Binary, (await ProjectFiles.Difference(Main, "image.bin")).Problem);
        await Refused(ErrorCodes.FileNotFound, () => Diff(".env"));
        await Refused(ErrorCodes.FileNotFound, () => Diff("ignored/x.txt"));
        Write("a.txt", new string('x', 600_000));
        Assert.Equal(FileProblem.TooLarge, (await ProjectFiles.Difference(Main, "a.txt")).Problem);
    }

    [Fact]
    public async Task Files_are_read_only_inside_the_project()
    {
        Commit();
        Write("new.log", "ignored");
        Write("deep/more/b.txt", "b");
        Write("keys/server.pem", "secret");
        File.WriteAllText(Path.Combine(_root, "outside.txt"), "outside");
        // Uma junction não precisa de administrador, e é o caminho mais fácil para fora da pasta.
        if (!OperatingSystem.IsWindows()) Directory.CreateSymbolicLink(Path.Combine(Repo, "link"), _root);
        else using (var link = Process.Start(new ProcessStartInfo("cmd", ["/c", "mklink", "/J", Path.Combine(Repo, "link"), _root]) { CreateNoWindow = true, RedirectStandardOutput = true })!) link.WaitForExit();
        Assert.True(File.Exists(Path.Combine(Repo, "link", "outside.txt")));

        var top = await ProjectFiles.Folder(Main, "");
        Assert.DoesNotContain(top.Entries, e => e.Name is ".git" or ".env" or "ignored" or "new.log" or "link");
        Assert.Equal([new("deep", true), new("keys", true), new FileEntry("src", true)], top.Entries.Where(e => e.IsFolder));
        Assert.Equal([".env.example", ".gitignore", "a.txt"], top.Entries.Where(e => !e.IsFolder).Select(e => e.Name));
        Assert.Equal([new FileEntry("more", true)], (await ProjectFiles.Folder(Main, "deep")).Entries);
        var keys = await ProjectFiles.Folder(Main, "keys");
        Assert.Equal((0, 1), (keys.Entries.Count, keys.Hidden));

        Assert.Equal("old\n", (await ProjectFiles.Read(Main, "src/ação [1].ts")).Text);
        foreach (var path in new[] { ".env", ".git/config", "keys/server.pem", "new.log", "missing.txt", "src", "link/outside.txt", "a*.txt" })
            await Refused(ErrorCodes.FileNotFound, () => ProjectFiles.Read(Main, path));
        foreach (var path in new[] { "", "../outside.txt", "src/../a.txt", "/a.txt", @"..\outside.txt", "C:/Windows/win.ini", ":/a.txt", "src/.. /a.txt" })
            await Refused(ErrorCodes.InvalidRequest, () => ProjectFiles.Read(Main, path));
        await Refused(ErrorCodes.InvalidRequest, () => ProjectFiles.Folder(Main, ".."));

        // Um projecto numa subpasta do repositório não vê o resto.
        var inner = new ProjectFiles.Place(Path.Combine(Repo, "src"), null);
        Write("a.txt", "changed");
        Assert.Empty((await ProjectFiles.Changes(inner)).Files);
        Assert.Equal(["ação [1].ts", "gone.txt"], (await ProjectFiles.Folder(inner, "")).Entries.Select(e => e.Name));
        await Refused(ErrorCodes.FilesNeedGit, () => ProjectFiles.Changes(new(_root, null)));
    }

    [Theory]
    [InlineData(".env", true), InlineData("a/.env.local", true), InlineData("prod.env", true), InlineData(".env.example", false), InlineData("src/environment.ts", false)]
    [InlineData("id_rsa", true), InlineData("x/id_ed25519.pub", true), InlineData("Cert.PFX", true), InlineData("secrets/a.txt", true), InlineData("credentials.json", true)]
    [InlineData("src/credentials.ts", false), InlineData("docs/secrets-policy.md", false), InlineData("keyboard.cs", false), InlineData(".gitignore", false), InlineData(".github/x.yml", false)]
    public void Secrets_are_recognised_by_name(string path, bool secret) => Assert.Equal(secret, ProjectFiles.IsSecret(path));

    [Fact]
    public async Task The_hub_shows_the_main_repository_and_the_copies()
    {
        await using var hub = await TestHub.Start();
        await hub.CreateAccount();
        var pair = await hub.PairTeam();
        var options = TestRunner.WriteLocalData(hub);
        var repo = Path.Combine(hub.Folder, "repo");
        Git(repo, "init", "-b", "main");
        Git(repo, "add", "-A");
        Git(repo, "commit", "-m", "Start");
        await using var runner = await TestRunner.Start(hub, pair, options);
        await hub.WaitForTeam(t => t.Online && t.Projects.Count == 1);
        var api = $"/api/teams/{pair.TeamId}/projects/demo";
        var started = await hub.Http.PostAsJsonAsync($"/api/teams/{pair.TeamId}/sessions", new StartSessionRequest("demo", SessionKind.Task, "fake", "default", "001-ready.md", Isolated: true));
        var session = (await started.Content.ReadFromJsonAsync<SessionInfo>())!;
        var copy = JsonSerializer.Deserialize<Orchestrator.Runner.Sessions.StoredSession>(File.ReadAllText(Path.Combine(options.SessionsDir, session.Id, "session.json")))!.Copy!;
        try
        {
            // Na cópia vê-se o que já foi commitado e o que ainda não; no repositório principal, nada.
            File.WriteAllText(Path.Combine(copy.Folder, "done.txt"), "committed\n");
            Git(copy.Folder, "add", "done.txt");
            Git(copy.Folder, "commit", "-m", "Agent");
            File.WriteAllText(Path.Combine(copy.Folder, "doing.txt"), "working\n");
            var changes = (await hub.Http.GetFromJsonAsync<ProjectChanges>($"{api}/changes?copy={session.Id}"))!;
            Assert.Equal((copy.Branch, "main"), (changes.Branch, changes.Base));
            Assert.Equal(["doing.txt", "done.txt"], changes.Files.Select(f => f.Path));
            Assert.Empty((await hub.Http.GetFromJsonAsync<ProjectChanges>($"{api}/changes"))!.Files);
            Assert.Contains("+committed", (await hub.Http.GetFromJsonAsync<FileText>($"{api}/changes/file?path=done.txt&copy={session.Id}"))!.Text);
            Assert.Equal("# Demo", (await hub.Http.GetFromJsonAsync<FileText>($"{api}/file?path=docs/CONTEXT.md"))!.Text);
            Assert.Contains((await hub.Http.GetFromJsonAsync<FolderContent>($"{api}/folder?path=docs"))!.Entries, e => e is { Name: "tasks", IsFolder: true });
            Assert.Equal(HttpStatusCode.NotFound, (await hub.Http.GetAsync($"{api}/file?path=.git/config")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await hub.Http.GetAsync($"{api}/changes?copy=other")).StatusCode);
        }
        finally
        {
            await hub.Http.PostAsync($"/api/teams/{pair.TeamId}/sessions/{session.Id}/stop", null);
            await hub.WaitForTeam(t => t.Sessions[0].Status == SessionStatus.Ended);
            (await hub.Http.PostAsJsonAsync($"/api/teams/{pair.TeamId}/sessions/{session.Id}/copy/remove", new { force = true })).EnsureSuccessStatusCode();
            foreach (var file in new DirectoryInfo(Path.Combine(repo, ".git")).EnumerateFiles("*", SearchOption.AllDirectories)) file.Attributes = FileAttributes.Normal;
        }
    }
}
