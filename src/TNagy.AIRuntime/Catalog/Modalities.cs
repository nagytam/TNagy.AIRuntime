namespace TNagy.AIRuntime.Catalog;

/// <summary>What a model accepts as input. <see cref="None"/> means the publisher does not state it.</summary>
[Flags]
public enum Modalities
{
    None = 0,
    Text = 1,
    Image = 2,
    Audio = 4,
    Video = 8,
    Document = 16,
}
