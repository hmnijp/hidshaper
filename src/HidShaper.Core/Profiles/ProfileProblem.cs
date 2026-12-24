namespace HidShaper.Core.Profiles;

public enum ProblemSeverity
{
    Error,
    Warning,
}

/// <summary>A single profile problem tied to a file and a JSON path inside it.</summary>
public sealed record ProfileProblem(string File, string Where, string Message, ProblemSeverity Severity = ProblemSeverity.Error)
{
    public override string ToString() =>
        string.IsNullOrEmpty(Where)
            ? $"{File}: {Message}"
            : $"{File}: {Where}: {Message}";
}

public sealed class ValidationReport
{
    public List<ProfileProblem> Problems { get; } = [];

    public bool HasErrors => Problems.Any(p => p.Severity == ProblemSeverity.Error);

    public int ErrorCount => Problems.Count(p => p.Severity == ProblemSeverity.Error);

    public int WarningCount => Problems.Count(p => p.Severity == ProblemSeverity.Warning);

    public void AddError(string file, string where, string message) =>
        Problems.Add(new ProfileProblem(file, where, message, ProblemSeverity.Error));

    public void AddWarning(string file, string where, string message) =>
        Problems.Add(new ProfileProblem(file, where, message, ProblemSeverity.Warning));

    public void AddRange(IEnumerable<ProfileProblem> problems) => Problems.AddRange(problems);
}

public sealed class ProfileException : Exception
{
    public ProfileException(string message) : base(message)
    {
    }

    public ProfileException(string message, IReadOnlyList<ProfileProblem> problems)
        : base(message + Environment.NewLine + string.Join(Environment.NewLine, problems.Select(p => "  " + p)))
    {
        Problems = problems;
    }

    public IReadOnlyList<ProfileProblem> Problems { get; } = [];
}
