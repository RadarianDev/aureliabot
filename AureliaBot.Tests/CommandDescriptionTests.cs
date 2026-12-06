using System.Reflection;
using Discord.Interactions;
using Xunit;

namespace AureliaBot.Tests;

public class CommandDescriptionTests
{
    private const int MaxLength = 100;

    private static IEnumerable<(string Where, string Description)> Descriptions()
    {
        foreach (var type in typeof(Bot).Assembly.GetTypes())
        {
            if (type.GetCustomAttribute<GroupAttribute>() is { } group)
                yield return (type.FullName!, group.Description);

            foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                var where = $"{type.FullName}.{method.Name}";
                if (method.GetCustomAttribute<SlashCommandAttribute>() is { } command)
                    yield return (where, command.Description);

                foreach (var parameter in method.GetParameters())
                    if (parameter.GetCustomAttribute<SummaryAttribute>() is { Description: { } summary })
                        yield return ($"{where}({parameter.Name})", summary);
            }
        }
    }

    [Fact]
    public void EveryDescription_FitsDiscordsLimit()
    {
        var tooLong = Descriptions()
            .Where(d => d.Description is { Length: > MaxLength })
            .Select(d => $"{d.Where}: {d.Description.Length} chars")
            .ToList();

        Assert.Empty(tooLong);
    }
}
