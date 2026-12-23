using TNagy.AIRuntime.Installation;
using TNagy.AIRuntime.Internal;

namespace TNagy.AIRuntime.Tests;

[TestClass]
public class PathSafetyTests
{
    [TestMethod]
    public void IsInside_accepts_a_path_under_a_directory_given_with_a_trailing_separator()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tnagy-models") + Path.DirectorySeparatorChar;
        var file = Path.Combine(directory, "m.gguf");

        Assert.IsTrue(PathSafety.IsInside(directory, file, StringComparison.Ordinal));
    }

    [TestMethod]
    public void IsInside_rejects_a_sibling_whose_name_starts_with_the_directory_name()
    {
        var directory = Path.Combine(Path.GetTempPath(), "tnagy-models");
        var sibling = directory + "-other" + Path.DirectorySeparatorChar + "m.gguf";

        Assert.IsFalse(PathSafety.IsInside(directory, sibling, StringComparison.Ordinal));
    }

    [TestMethod]
    public void WithTrailingSeparator_keeps_a_root_as_it_is()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;

        Assert.AreEqual(root, PathSafety.WithTrailingSeparator(root));
    }

    [TestMethod]
    public void Archive_entries_resolve_inside_a_destination_given_with_a_trailing_separator()
    {
        var destination = Path.Combine(Path.GetTempPath(), "tnagy-unpack");

        var target = ReleaseArchive.Inside(destination + Path.DirectorySeparatorChar, "bin/ollama");

        Assert.IsNotNull(target);
        StringAssert.StartsWith(target, Path.GetFullPath(destination));
    }
}
