using System.Text.Json;

namespace Scm4059.Contracts;

public sealed record ResourceConfig(string Id, string Name, int Capacity);
public sealed record AssignmentConfig(int AssignmentNumber, string Project, string ServiceA,
    string ServiceB, string Namespace, BusinessRule BusinessRule, IReadOnlyList<ResourceConfig> Resources)
{
    public static AssignmentConfig Load(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("Assignment configuration was not found.", path);
        var value = JsonSerializer.Deserialize<AssignmentConfig>(File.ReadAllText(path),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (value is null || value.AssignmentNumber <= 0 || value.Resources.Count == 0 ||
            value.Resources.Any(r => r.Capacity <= 0 || string.IsNullOrWhiteSpace(r.Id)))
            throw new InvalidDataException("Assignment configuration is invalid.");
        return value;
    }
}
public sealed record BusinessRule(string Unit, string CreditsPerRental,
    int MinimumRentalDays, int MaximumRentalDays);
