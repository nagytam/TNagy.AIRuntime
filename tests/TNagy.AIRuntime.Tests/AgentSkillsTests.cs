using Microsoft.Extensions.AI;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using TNagy.AIRuntime.Internal;
using TNagy.AIRuntime.Skills;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class AgentSkillsTests
{
    private readonly List<string> _directories = [];

    [TestCleanup]
    public void Cleanup()
    {
        foreach (string directory in _directories)
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private string NewDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "agent-skills-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        _directories.Add(directory);
        return directory;
    }

    private void WriteSkill(string root, string folder, string name, string description, string body)
    {
        string dir = Path.Combine(root, folder);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "SKILL.md"),
            $"---\nname: {name}\ndescription: \"{description}\"\n---\n{body}\n");
    }

    private static async Task<string?> Invoke(AgentSkills skills, string tool, params (string Key, object? Value)[] args)
    {
        AIFunction function = (AIFunction)skills.Tools.Single(t => t.Name == tool);
        var arguments = new AIFunctionArguments();
        foreach ((string key, object? value) in args)
        {
            arguments[key] = value;
        }

        object? result = await function.InvokeAsync(arguments);
        return result is System.Text.Json.JsonElement element ? element.GetString() : result?.ToString();
    }

    [TestMethod]
    public void Load_reads_front_matter_and_body_and_ignores_folders_without_a_skill_file()
    {
        string root = NewDirectory();
        WriteSkill(root, "pdf-forms", "pdf-forms", "Fills PDF forms.", "Step one.");
        Directory.CreateDirectory(Path.Combine(root, "not-a-skill"));

        AgentSkills skills = AgentSkills.Load(root);

        AgentSkill skill = skills.Skills.Single();
        Assert.AreEqual("pdf-forms", skill.Name);
        Assert.AreEqual("Fills PDF forms.", skill.Description);
        Assert.AreEqual("Step one.", skill.Instructions);
        Assert.IsTrue(skills.Instructions.Contains("pdf-forms: Fills PDF forms.", StringComparison.Ordinal));
    }

    [TestMethod]
    [DataRow(">\n  Fills PDF forms.\n  Use it for forms.", "Fills PDF forms. Use it for forms.")]
    [DataRow(">-\n  Fills PDF forms.\n\n  Use it for forms.", "Fills PDF forms.\nUse it for forms.")]
    [DataRow(">\n  Steps:\n    - fill\n  Done.", "Steps:\n  - fill\nDone.")]
    [DataRow("|\n  Fills PDF forms.\n  Use it for forms.", "Fills PDF forms.\nUse it for forms.")]
    [DataRow("|2-\n    indented\n  plain", "indented\nplain")]
    [DataRow("> # folded\n  Fills PDF forms.", "Fills PDF forms.")]
    [DataRow("Fills PDF forms.\n  Use it for forms.", "Fills PDF forms. Use it for forms.")]
    [DataRow("\n  Fills PDF forms.", "Fills PDF forms.")]
    [DataRow("\"Fills PDF forms.\n  Use it for forms.\"", "Fills PDF forms. Use it for forms.")]
    public void Load_reads_a_description_that_spans_lines(string yaml, string expected)
    {
        string root = NewDirectory();
        Directory.CreateDirectory(Path.Combine(root, "pdf-forms"));
        File.WriteAllText(Path.Combine(root, "pdf-forms", "SKILL.md"),
            $"---\nname: pdf-forms\ndescription: {yaml}\nlicense: MIT\n---\nBody.\n".Replace("\n", "\r\n"));

        AgentSkill skill = AgentSkills.Load(root).Skills.Single();

        Assert.AreEqual(expected, skill.Description);
        Assert.AreEqual("Body.", skill.Instructions);
    }

    [TestMethod]
    public void Load_ignores_keys_nested_under_another_key()
    {
        string root = NewDirectory();
        Directory.CreateDirectory(Path.Combine(root, "outer"));
        File.WriteAllText(Path.Combine(root, "outer", "SKILL.md"),
            "---\nname: outer\ndescription: Outer.\nmetadata:\n  name: inner\n  description: Inner.\n---\nBody.");

        AgentSkill skill = AgentSkills.Load(root).Skills.Single();

        Assert.AreEqual("outer", skill.Name);
        Assert.AreEqual("Outer.", skill.Description);
    }

    [TestMethod]
    public void Load_rejects_an_empty_block_description()
    {
        string root = NewDirectory();
        Directory.CreateDirectory(Path.Combine(root, "empty"));
        File.WriteAllText(Path.Combine(root, "empty", "SKILL.md"), "---\nname: empty\ndescription: >\n---\nBody.");

        Assert.Throws<LocalAIException>(() => AgentSkills.Load(root));
    }

    [TestMethod]
    public void Load_rejects_an_invalid_name()
    {
        string root = NewDirectory();
        WriteSkill(root, "bad", "Bad Name", "Something.", "Body.");

        Assert.Throws<LocalAIException>(() => AgentSkills.Load(root));
    }

    [TestMethod]
    public void Load_rejects_a_missing_description()
    {
        string root = NewDirectory();
        Directory.CreateDirectory(Path.Combine(root, "nodesc"));
        File.WriteAllText(Path.Combine(root, "nodesc", "SKILL.md"), "---\nname: nodesc\n---\nBody.");

        Assert.Throws<LocalAIException>(() => AgentSkills.Load(root));
    }

    [TestMethod]
    public void Load_rejects_two_skills_with_the_same_name()
    {
        string root = NewDirectory();
        WriteSkill(root, "a", "same", "First.", "A.");
        WriteSkill(root, "b", "same", "Second.", "B.");

        Assert.Throws<LocalAIException>(() => AgentSkills.Load(root));
    }

    [TestMethod]
    public async Task Load_skill_returns_the_instructions_and_names_the_available_skills_when_unknown()
    {
        string root = NewDirectory();
        WriteSkill(root, "greeting", "greeting", "Greets people.", "Say hello.");
        AgentSkills skills = AgentSkills.Load(root);

        Assert.AreEqual("Say hello.", await Invoke(skills, "load_skill", ("name", "greeting")));
        Assert.IsTrue((await Invoke(skills, "load_skill", ("name", "missing")))!.Contains("greeting", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Read_skill_file_returns_a_file_inside_the_skill_folder_only()
    {
        string root = NewDirectory();
        WriteSkill(root, "tool", "tool", "Uses a tool.", "See reference.");
        File.WriteAllText(Path.Combine(root, "tool", "reference.md"), "reference text");
        File.WriteAllText(Path.Combine(root, "secret.txt"), "outside");
        AgentSkills skills = AgentSkills.Load(root);

        Assert.AreEqual("reference text", await Invoke(skills, "read_skill_file", ("name", "tool"), ("path", "reference.md")));

        string escaped = await Invoke(skills, "read_skill_file", ("name", "tool"), ("path", "../secret.txt")) ?? string.Empty;
        Assert.AreNotEqual("outside", escaped);
        Assert.IsTrue(escaped.Contains("No file", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Decorate_adds_the_skill_list_and_tools_to_each_request()
    {
        string root = NewDirectory();
        WriteSkill(root, "greeting", "greeting", "Greets people.", "Say hello.");
        AgentSkills skills = AgentSkills.Load(root);

        var inner = new Mock<IChatClient>();
        List<ChatMessage>? sentMessages = null;
        ChatOptions? sentOptions = null;
        inner.Setup(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken>((m, o, _) => { sentMessages = m.ToList(); sentOptions = o; })
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, "hi")));

        IChatClient client = ChatClientPipeline.Decorate(inner.Object, new ChatClientOptions { Skills = skills }, fallbackByDefault: false);
        await client.GetResponseAsync("hello");

        Assert.AreEqual(ChatRole.System, sentMessages![0].Role);
        Assert.IsTrue(sentMessages[0].Text.Contains("greeting", StringComparison.Ordinal));
        Assert.AreEqual(ChatRole.User, sentMessages[1].Role);
        CollectionAssert.AreEquivalent(new[] { "load_skill", "read_skill_file" }, sentOptions!.Tools!.Select(t => t.Name).ToArray());
    }

    [TestMethod]
    public async Task An_empty_skill_set_adds_nothing_to_the_request()
    {
        var inner = new Mock<IChatClient>();
        List<ChatMessage>? sentMessages = null;
        inner.Setup(c => c.GetResponseAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<ChatOptions?>(), It.IsAny<CancellationToken>()))
            .Callback<IEnumerable<ChatMessage>, ChatOptions?, CancellationToken>((m, _, _) => sentMessages = m.ToList())
            .ReturnsAsync(new ChatResponse(new ChatMessage(ChatRole.Assistant, "hi")));

        IChatClient client = ChatClientPipeline.Decorate(
            inner.Object,
            new ChatClientOptions { Skills = AgentSkills.FromSkills([]) },
            fallbackByDefault: false);
        await client.GetResponseAsync("hello");

        Assert.AreEqual(1, sentMessages!.Count);
    }
}
