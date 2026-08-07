using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AgentSkills.Sdk.Tasks;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Xunit;

namespace AgentSkills.Sdk.Tests;

/// <summary>Captures error events so AGSK codes can be asserted.</summary>
internal sealed class FakeBuildEngine : IBuildEngine
{
    public List<BuildErrorEventArgs> Errors { get; } = new List<BuildErrorEventArgs>();
    public List<BuildWarningEventArgs> Warnings { get; } = new List<BuildWarningEventArgs>();

    public bool ContinueOnError => false;
    public int LineNumberOfTaskNode => 0;
    public int ColumnNumberOfTaskNode => 0;
    public string ProjectFileOfTaskNode => "test";

    public void LogErrorEvent(BuildErrorEventArgs e)
    {
        Errors.Add(e);
    }

    public void LogWarningEvent(BuildWarningEventArgs e)
    {
        Warnings.Add(e);
    }

    public void LogMessageEvent(BuildMessageEventArgs e)
    {
    }

    public void LogCustomEvent(CustomBuildEventArgs e)
    {
    }

    public bool BuildProjectFile(string projectFileName, string[] targetNames, IDictionary globalProperties, IDictionary targetOutputs)
    {
        throw new NotSupportedException();
    }
}

public sealed class PackTaskTests : IDisposable
{
    private readonly string _workDirectory;
    private readonly FakeBuildEngine _engine;

    public PackTaskTests()
    {
        _workDirectory = Path.Combine(Path.GetTempPath(), "agsk-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workDirectory);
        _engine = new FakeBuildEngine();
    }

    public void Dispose()
    {
        Directory.Delete(_workDirectory, recursive: true);
    }

    private AgentSkillsGeneratePackTask NewTask()
    {
        return new AgentSkillsGeneratePackTask
        {
            BuildEngine = _engine,
            PackageId = "FixtureLib",
            PackageVersion = "1.0.0",
            StagingDirectory = Path.Combine(_workDirectory, "staging"),
            ProjectDirectory = _workDirectory,
            ConsumerFlagName = "FixtureLibAgentSkills",
            BuildFolderName = "net10.0",
        };
    }

    private string ErrorCodes()
    {
        return string.Join(",", _engine.Errors.Select(e => e.Code));
    }

    [Fact]
    public void Both_full_and_body_file_fail_with_AGSK006()
    {
        AgentSkillsGeneratePackTask task = NewTask();
        task.BodyFile = "body.md";
        task.FullFile = "SKILL.md";

        Assert.False(task.Execute());
        Assert.Equal("AGSK006", ErrorCodes());
    }

    [Fact]
    public void Missing_body_file_fails_with_AGSK003()
    {
        AgentSkillsGeneratePackTask task = NewTask();
        task.BodyFile = "does-not-exist.md";

        Assert.False(task.Execute());
        Assert.Equal("AGSK003", ErrorCodes());
    }

    [Fact]
    public void Missing_full_file_fails_with_AGSK005()
    {
        AgentSkillsGeneratePackTask task = NewTask();
        task.FullFile = "does-not-exist.md";

        Assert.False(task.Execute());
        Assert.Equal("AGSK005", ErrorCodes());
    }

    [Fact]
    public void Name_overflow_fails_with_AGSK001()
    {
        AgentSkillsGeneratePackTask task = NewTask();
        task.PackageId = new string('a', 60);

        Assert.False(task.Execute());
        Assert.Equal("AGSK001", ErrorCodes());
    }

    [Fact]
    public void Invalid_name_override_fails_with_AGSK002()
    {
        AgentSkillsGeneratePackTask task = NewTask();
        task.NameOverride = "Not--Valid";

        Assert.False(task.Execute());
        Assert.Equal("AGSK002", ErrorCodes());
    }

    [Fact]
    public void Oversized_description_fails_with_AGSK004()
    {
        AgentSkillsGeneratePackTask task = NewTask();
        task.DescriptionOverride = new string('d', 1025);

        Assert.False(task.Execute());
        Assert.Equal("AGSK004", ErrorCodes());
    }

    [Fact]
    public void Scaffold_run_stages_variants_and_targets()
    {
        AgentSkillsGeneratePackTask task = NewTask();
        task.PackageDescription = "A fixture.";

        Assert.True(task.Execute(), ErrorCodes());

        string claude = File.ReadAllText(Path.Combine(task.StagingDirectory, "SKILL.claude.md"));
        Assert.StartsWith("---\nname: use-fixturelib-v1-0-0\n", claude);
        Assert.Contains("# FixtureLib guide", claude);

        string[] packagePaths = task.PackageFiles.Select(f => f.GetMetadata("PackagePath")).ToArray();
        Assert.Contains("agent-assets/SKILL.claude.md", packagePaths);
        Assert.Contains("agent-assets/SKILL.agents.md", packagePaths);
        Assert.Contains("build/net10.0/FixtureLib.targets", packagePaths);
    }

    [Fact]
    public void Build_folder_name_scopes_the_consumer_targets()
    {
        AgentSkillsGeneratePackTask task = NewTask();
        task.BuildFolderName = "net10.0-windows10.0.19041";

        Assert.True(task.Execute(), ErrorCodes());

        string[] packagePaths = task.PackageFiles.Select(f => f.GetMetadata("PackagePath")).ToArray();
        Assert.Contains("build/net10.0-windows10.0.19041/FixtureLib.targets", packagePaths);
        // A flat build/ entry lets NuGet call the package compatible with every
        // consumer framework, which hides NU1202 behind CS0234/CS0246.
        Assert.DoesNotContain("build/FixtureLib.targets", packagePaths);
    }

    [Fact]
    public void Later_target_frameworks_contribute_only_the_consumer_targets()
    {
        AgentSkillsGeneratePackTask task = NewTask();
        task.BuildFolderName = "netstandard2.0";
        task.IncludeSharedContent = false;

        Assert.True(task.Execute(), ErrorCodes());

        string[] packagePaths = task.PackageFiles.Select(f => f.GetMetadata("PackagePath")).ToArray();
        Assert.Equal(new[] { "build/netstandard2.0/FixtureLib.targets" }, packagePaths);
    }

    [Fact]
    public void Full_file_passes_through_to_both_variants()
    {
        string fullPath = Path.Combine(_workDirectory, "SKILL.md");
        File.WriteAllText(fullPath, "---\nname: custom\n---\nAs-is body.\n");
        AgentSkillsGeneratePackTask task = NewTask();
        task.FullFile = "SKILL.md";

        Assert.True(task.Execute(), ErrorCodes());

        string claude = File.ReadAllText(Path.Combine(task.StagingDirectory, "SKILL.claude.md"));
        string agents = File.ReadAllText(Path.Combine(task.StagingDirectory, "SKILL.agents.md"));
        Assert.Equal("---\nname: custom\n---\nAs-is body.\n", claude);
        Assert.Equal(claude, agents);
    }

    [Fact]
    public void Payload_preserves_recursive_dir_and_buckets()
    {
        string docPath = Path.Combine(_workDirectory, "api.md");
        File.WriteAllText(docPath, "# api");
        TaskItem reference = new TaskItem(docPath);
        reference.SetMetadata("RecursiveDir", "guides\\nested\\");

        AgentSkillsGeneratePackTask task = NewTask();
        task.ReferenceFiles = new ITaskItem[] { reference };

        Assert.True(task.Execute(), ErrorCodes());
        string[] packagePaths = task.PackageFiles.Select(f => f.GetMetadata("PackagePath")).ToArray();
        Assert.Contains("agent-assets/payload/references/guides/nested/api.md", packagePaths);
    }

    [Fact]
    public void Readme_joins_references_unless_path_taken()
    {
        string readmePath = Path.Combine(_workDirectory, "README.md");
        File.WriteAllText(readmePath, "# readme");

        AgentSkillsGeneratePackTask withReadme = NewTask();
        withReadme.ReadmeFile = "README.md";
        Assert.True(withReadme.Execute(), ErrorCodes());
        Assert.Contains("agent-assets/payload/references/README.md",
            withReadme.PackageFiles.Select(f => f.GetMetadata("PackagePath")));

        // A maintainer-supplied references/README.md wins over PackageReadmeFile.
        string ownReadme = Path.Combine(_workDirectory, "own-README.md");
        File.WriteAllText(ownReadme, "# mine");
        TaskItem reference = new TaskItem(ownReadme);
        // Rename target: Filename+Extension come from the source; use a file
        // literally named README.md in a different directory instead.
        string docsDirectory = Path.Combine(_workDirectory, "docs");
        Directory.CreateDirectory(docsDirectory);
        string docsReadme = Path.Combine(docsDirectory, "README.md");
        File.WriteAllText(docsReadme, "# mine");
        TaskItem docsItem = new TaskItem(docsReadme);

        AgentSkillsGeneratePackTask deduped = NewTask();
        deduped.StagingDirectory = Path.Combine(_workDirectory, "staging2");
        deduped.ReadmeFile = "README.md";
        deduped.ReferenceFiles = new ITaskItem[] { docsItem };
        Assert.True(deduped.Execute(), ErrorCodes());

        ITaskItem[] readmeEntries = deduped.PackageFiles
            .Where(f => f.GetMetadata("PackagePath") == "agent-assets/payload/references/README.md")
            .ToArray();
        Assert.Single(readmeEntries);
        Assert.Equal(docsReadme, readmeEntries[0].ItemSpec);
    }

    [Fact]
    public void XmlDocs_opt_in_packs_xml_verbatim_guide_and_scaffold_pointer()
    {
        string xmlPath = Path.Combine(_workDirectory, "FixtureLib.xml");
        File.WriteAllText(xmlPath, "<doc><members /></doc>");

        AgentSkillsGeneratePackTask task = NewTask();
        task.IncludeXmlDocs = "true";
        task.XmlDocFile = xmlPath;

        Assert.True(task.Execute(), ErrorCodes());

        ITaskItem[] xmlEntries = task.PackageFiles
            .Where(f => f.GetMetadata("PackagePath") == "agent-assets/payload/references/api-docs.xml")
            .ToArray();
        Assert.Single(xmlEntries);
        Assert.Equal(xmlPath, xmlEntries[0].ItemSpec); // verbatim: source IS the compiler file

        ITaskItem[] guideEntries = task.PackageFiles
            .Where(f => f.GetMetadata("PackagePath") == "agent-assets/payload/references/api-docs-guide.md")
            .ToArray();
        Assert.Single(guideEntries);
        string guide = File.ReadAllText(guideEntries[0].ItemSpec);
        Assert.Contains("M:", guide);   // ID grammar documented
        Assert.Contains("grep", guide); // navigation recipe documented

        // Scaffolded body points at the shipped XML docs.
        string claude = File.ReadAllText(Path.Combine(task.StagingDirectory, "SKILL.claude.md"));
        Assert.Contains("references/api-docs.xml", claude);
    }

    [Fact]
    public void XmlDocs_opt_in_without_xml_file_fails_with_AGSK007()
    {
        AgentSkillsGeneratePackTask task = NewTask();
        task.IncludeXmlDocs = "true";
        task.XmlDocFile = Path.Combine(_workDirectory, "does-not-exist.xml");

        Assert.False(task.Execute());
        Assert.Equal("AGSK007", ErrorCodes());

        AgentSkillsGeneratePackTask emptyPath = NewTask();
        emptyPath.IncludeXmlDocs = "true";

        Assert.False(emptyPath.Execute());
    }

    [Fact]
    public void Maintainer_files_win_over_generated_xml_docs()
    {
        string xmlPath = Path.Combine(_workDirectory, "FixtureLib.xml");
        File.WriteAllText(xmlPath, "<doc><members /></doc>");
        string ownXml = Path.Combine(_workDirectory, "api-docs.xml");
        File.WriteAllText(ownXml, "<doc>mine</doc>");
        TaskItem ownItem = new TaskItem(ownXml);

        AgentSkillsGeneratePackTask task = NewTask();
        task.IncludeXmlDocs = "true";
        task.XmlDocFile = xmlPath;
        task.ReferenceFiles = new ITaskItem[] { ownItem };

        Assert.True(task.Execute(), ErrorCodes());

        ITaskItem[] xmlEntries = task.PackageFiles
            .Where(f => f.GetMetadata("PackagePath") == "agent-assets/payload/references/api-docs.xml")
            .ToArray();
        Assert.Single(xmlEntries);
        Assert.Equal(ownXml, xmlEntries[0].ItemSpec);
    }

    [Fact]
    public void XmlDocs_off_by_default_packs_nothing_extra()
    {
        AgentSkillsGeneratePackTask task = NewTask();

        Assert.True(task.Execute(), ErrorCodes());
        Assert.DoesNotContain(task.PackageFiles,
            f => f.GetMetadata("PackagePath").Contains("api-docs"));
    }
}
