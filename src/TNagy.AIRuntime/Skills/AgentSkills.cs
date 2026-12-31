using System.ComponentModel;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using TNagy.AIRuntime.Internal;

namespace TNagy.AIRuntime.Skills;

/// <summary>
/// One skill: a folder with a <c>SKILL.md</c> file (YAML front matter with <c>name</c> and <c>description</c>, then the
/// instructions) and optional files the instructions refer to.
/// </summary>
/// <param name="Name">The skill's name, lowercase letters, digits and hyphens, at most 64 characters.</param>
/// <param name="Description">When to use the skill. The model reads it to decide whether to load the skill.</param>
/// <param name="Instructions">The body of <c>SKILL.md</c>, after the front matter.</param>
/// <param name="Directory">The folder the skill was loaded from.</param>
public sealed record AgentSkill(string Name, string Description, string Instructions, string Directory);

/// <summary>
/// A set of skills a model can use. Pass it in <see cref="ChatClientOptions.Skills"/>: the library tells the model which
/// skills exist, and gives it two tools. <c>load_skill</c> returns a skill's instructions, and <c>read_skill_file</c>
/// returns a file from the skill's folder. The model loads a skill only when its description fits the task, so the
/// instructions of unused skills do not take up context.
/// </summary>
public sealed class AgentSkills
{
    /// <summary>Largest <c>SKILL.md</c> or skill file the library reads, in bytes.</summary>
    public const int MaxFileBytes = 256 * 1024;

    private static readonly Regex NamePattern = new("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.CultureInvariant);

    // A block text header: the style, an optional indentation digit and chomping sign in either order, and maybe a comment.
    private static readonly Regex BlockHeader = new(
        @"^(?<style>[>|])(?:(?<indent>[1-9])[+-]?|[+-](?<indent>[1-9])?)?(?:\s+#.*)?$", RegexOptions.CultureInvariant);

    private readonly Dictionary<string, AgentSkill> _byName;

    private AgentSkills(IReadOnlyList<AgentSkill> skills)
    {
        Skills = skills;
        _byName = skills.ToDictionary(s => s.Name, StringComparer.Ordinal);
        Tools =
        [
            AIFunctionFactory.Create(LoadSkill, name: "load_skill", description:
                "Returns the instructions of a skill listed in the skills section. Call it before you start a task that matches the skill's description."),
            AIFunctionFactory.Create(ReadSkillFile, name: "read_skill_file", description:
                "Returns a file from a skill's folder, given the skill name and a path relative to that folder. Use it for files the skill's instructions refer to."),
        ];
    }

    /// <summary>The skills in this set, in the order they were found.</summary>
    public IReadOnlyList<AgentSkill> Skills { get; }

    /// <summary>The <c>load_skill</c> and <c>read_skill_file</c> tools. They are added to each request by the chat client.</summary>
    public IReadOnlyList<AITool> Tools { get; }

    /// <summary>
    /// Loads every skill in <paramref name="skillsDirectory"/>: each subfolder that holds a <c>SKILL.md</c> file. Other
    /// entries are ignored. A folder with a <c>SKILL.md</c> that is not valid stops the load.
    /// </summary>
    /// <exception cref="LocalAIException">A skill file is missing its name or description, has an invalid name, is too large, or two skills share a name.</exception>
    /// <exception cref="DirectoryNotFoundException"><paramref name="skillsDirectory"/> does not exist.</exception>
    public static AgentSkills Load(string skillsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(skillsDirectory);
        if (!Directory.Exists(skillsDirectory))
        {
            throw new DirectoryNotFoundException($"Skills directory '{skillsDirectory}' does not exist.");
        }

        var skills = new List<AgentSkill>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (string folder in Directory.EnumerateDirectories(skillsDirectory).OrderBy(d => d, StringComparer.Ordinal))
        {
            string file = Path.Combine(folder, "SKILL.md");
            if (!File.Exists(file))
            {
                continue;
            }

            AgentSkill skill = Parse(file, folder);
            if (!names.Add(skill.Name))
            {
                throw new LocalAIException($"Two skills are named '{skill.Name}'. Skill names must be unique.");
            }

            skills.Add(skill);
        }

        return new AgentSkills(skills);
    }

    /// <summary>Creates a set from skills already in memory. Skills created this way have no folder, so <c>read_skill_file</c> finds no files.</summary>
    /// <exception cref="LocalAIException">Two skills share a name, or a name is not valid.</exception>
    public static AgentSkills FromSkills(IEnumerable<AgentSkill> skills)
    {
        ArgumentNullException.ThrowIfNull(skills);
        var list = new List<AgentSkill>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (AgentSkill skill in skills)
        {
            ArgumentNullException.ThrowIfNull(skill);
            ValidateName(skill.Name);
            ArgumentException.ThrowIfNullOrWhiteSpace(skill.Description);
            if (!names.Add(skill.Name))
            {
                throw new LocalAIException($"Two skills are named '{skill.Name}'. Skill names must be unique.");
            }

            list.Add(skill);
        }

        return new AgentSkills(list);
    }

    /// <summary>
    /// The text the chat client adds as a system message: the skills with their descriptions, and how to use the tools.
    /// Empty when the set has no skills.
    /// </summary>
    public string Instructions
    {
        get
        {
            if (Skills.Count == 0)
            {
                return string.Empty;
            }

            var text = new StringBuilder();
            text.AppendLine("You have skills, each a set of instructions for one kind of task:");
            foreach (AgentSkill skill in Skills)
            {
                text.Append("- ").Append(skill.Name).Append(": ").AppendLine(skill.Description);
            }

            text.AppendLine();
            text.AppendLine("When a task matches a skill's description, call load_skill with its name first and follow the instructions it returns.");
            text.Append("Call read_skill_file to read a file that those instructions refer to.");
            return text.ToString();
        }
    }

    private string LoadSkill(
        [Description("The name of the skill, as listed in the skills section.")] string name)
    {
        if (!_byName.TryGetValue(name ?? string.Empty, out AgentSkill? skill))
        {
            return $"No skill is named '{name}'. Available skills: {string.Join(", ", _byName.Keys)}.";
        }

        return skill.Instructions;
    }

    private string ReadSkillFile(
        [Description("The name of the skill.")] string name,
        [Description("The file's path relative to the skill's folder, for example 'reference/forms.md'.")] string path)
    {
        if (!_byName.TryGetValue(name ?? string.Empty, out AgentSkill? skill))
        {
            return $"No skill is named '{name}'.";
        }

        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path))
        {
            return "The path must be relative to the skill's folder.";
        }

        string root = Path.GetFullPath(skill.Directory);
        string full = Path.GetFullPath(Path.Combine(root, path));
        if (!PathSafety.IsInside(root, full, PathSafety.PathComparison) || !File.Exists(full))
        {
            return $"No file '{path}' in skill '{name}'.";
        }

        if (new FileInfo(full).Length > MaxFileBytes)
        {
            return $"The file '{path}' is larger than {MaxFileBytes} bytes.";
        }

        return File.ReadAllText(full);
    }

    private static AgentSkill Parse(string file, string folder)
    {
        if (new FileInfo(file).Length > MaxFileBytes)
        {
            throw new LocalAIException($"'{file}' is larger than {MaxFileBytes} bytes.");
        }

        string text = File.ReadAllText(file).Replace("\r\n", "\n");
        string[] lines = text.Split('\n');
        if (lines.Length == 0 || lines[0].Trim() != "---")
        {
            throw new LocalAIException($"'{file}' has no front matter. It must start with a line of three dashes.");
        }

        int end = Array.FindIndex(lines, 1, l => l.Trim() == "---");
        if (end < 0)
        {
            throw new LocalAIException($"'{file}' has front matter that does not end with a line of three dashes.");
        }

        string? name = null;
        string? description = null;
        for (int i = 1; i < end; i++)
        {
            // An indented line belongs to the key above it, so it never starts a key of its own.
            int colon = lines[i].IndexOf(':');
            if (colon <= 0 || char.IsWhiteSpace(lines[i][0]))
            {
                continue;
            }

            string key = lines[i][..colon].Trim();
            string value = ReadValue(lines[i][(colon + 1)..].Trim(), lines[(i + 1)..end]);
            if (key == "name")
            {
                name = value;
            }
            else if (key == "description")
            {
                description = value;
            }
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new LocalAIException($"'{file}' has no name in its front matter.");
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            throw new LocalAIException($"Skill '{name}' has no description in its front matter.");
        }

        ValidateName(name);
        string body = string.Join('\n', lines.Skip(end + 1)).Trim();
        return new AgentSkill(name, description, body, folder);
    }

    /// <summary>
    /// The value of a front matter key: the text after the colon together with the indented lines below it. This covers the
    /// YAML forms skill files use: plain and quoted text over several lines, and block text (<c>&gt;</c> and <c>|</c>).
    /// </summary>
    private static string ReadValue(string first, string[] following)
    {
        string[] continuation = following.TakeWhile(l => string.IsNullOrWhiteSpace(l) || char.IsWhiteSpace(l[0])).ToArray();
        Match block = BlockHeader.Match(first);
        if (!block.Success)
        {
            IEnumerable<string> parts = continuation.Select(l => l.Trim()).Prepend(first).Where(l => l.Length > 0);
            return Unquote(string.Join(' ', parts));
        }

        // The block's indentation is the header's digit when it has one, otherwise that of its first line with text.
        int indent = block.Groups["indent"].Success
            ? block.Groups["indent"].Value[0] - '0'
            : continuation.Where(l => !string.IsNullOrWhiteSpace(l)).Select(Indentation).FirstOrDefault();
        string[] text = continuation.Select(l => l.Length > indent ? l[indent..] : string.Empty).ToArray();
        return (block.Groups["style"].Value == "|" ? string.Join('\n', text) : Fold(text)).Trim();
    }

    private static int Indentation(string line) => line.Length - line.TrimStart().Length;

    /// <summary>
    /// Joins the lines of a folded block: lines of one paragraph with a space, while an empty line or a more indented line
    /// keeps its line break.
    /// </summary>
    private static string Fold(string[] lines)
    {
        var text = new StringBuilder();
        string? previous = null;
        int emptyLines = 0;
        foreach (string line in lines)
        {
            if (line.Length == 0)
            {
                emptyLines++;
                continue;
            }

            if (previous is not null)
            {
                bool keepsBreak = char.IsWhiteSpace(line[0]) || char.IsWhiteSpace(previous[0]);
                if (emptyLines == 0 && !keepsBreak)
                {
                    text.Append(' ');
                }
                else
                {
                    text.Append('\n', emptyLines + (keepsBreak ? 1 : 0));
                }
            }

            text.Append(line);
            previous = line;
            emptyLines = 0;
        }

        return text.ToString();
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 64 || !NamePattern.IsMatch(name))
        {
            throw new LocalAIException(
                $"Skill name '{name}' is not valid. Use up to 64 lowercase letters, digits and single hyphens, for example 'pdf-forms'.");
        }
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && (value[0] == '"' && value[^1] == '"' || value[0] == '\'' && value[^1] == '\''))
        {
            return value[1..^1];
        }

        return value;
    }
}
