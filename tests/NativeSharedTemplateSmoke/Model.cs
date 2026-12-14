namespace SharedTemplates;

public sealed record Loan(string Name, string Code)
{
    public Part Detail { get; } = new("Nested", "N1");
}
public sealed record Part(string Name, string Code);

public sealed class Model
{
    public Loan[] Rows { get; } = [new Loan("Camera", "C1")];
    public Loan Selection => Rows[0];
}
