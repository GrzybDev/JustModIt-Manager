using System.Text;
using JustModIt.Manager.Core.Collections;

namespace JustModIt.Manager.Creator.Steps;

/// <summary>A module's arguments as one line, the way authors type them or paste them from a terminal.</summary>
public static class CommandLine
{
    /// <summary>
    /// The arguments a text holds, separated by spaces and line ends. Double quotes keep text together, with <c>\"</c> for a quote
    /// inside them; single quotes do so only around a whole argument, since FFmpeg's filters hold such quotes of their own.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="program">The program whose name a pasted command may start with, which is no argument; empty for none.</param>
    public static ValueList<string> Parse(string text, string program = "")
    {
        List<string> arguments = [];
        var argument = new StringBuilder();
        var (isStarted, quote) = (false, '\0');
        for (var i = 0; i < text.Length; i++)
        {
            var (letter, next) = (text[i], i + 1 < text.Length ? text[i + 1] : '\0');
            if (quote == '"' && letter == '\\' && next == '"')
            {
                argument.Append('"');
                i++;
            }
            else if (quote != '\0' && letter == quote)
            {
                quote = '\0';
            }
            else if (quote == '\0' && (letter == '"' || (letter == '\'' && !isStarted)))
            {
                (isStarted, quote) = (true, letter);
            }
            // A backslash at the end of a line only says that a pasted command goes on in the next one.
            else if (quote == '\0' && (char.IsWhiteSpace(letter) || (letter == '\\' && next is '\r' or '\n')))
            {
                End();
            }
            else
            {
                argument.Append(letter);
                isStarted = true;
            }
        }

        End();
        return [.. arguments.Skip(program.Length > 0 && IsProgram(arguments.FirstOrDefault("")) ? 1 : 0)];

        bool IsProgram(string argument) => argument.Split('/', '\\')[^1].ToLowerInvariant() is var name && (name == program || name == program + ".exe");

        void End()
        {
            if (isStarted)
            {
                arguments.Add(argument.ToString());
                argument.Clear();
                isStarted = false;
            }
        }
    }

    /// <summary>Writes arguments as a text that <see cref="Parse"/> reads back as they are.</summary>
    /// <param name="arguments">The arguments.</param>
    public static string Format(IEnumerable<string> arguments) => string.Join(' ', arguments.Select(argument =>
    {
        if (argument.Length > 0 && argument[0] != '\'' && !argument.Any(letter => letter == '"' || char.IsWhiteSpace(letter)))
        {
            return argument;
        }

        // Backslashes at the end stand after the closing quote, which they would turn into one of the argument's.
        var quoted = argument.TrimEnd('\\');
        return $"\"{quoted.Replace("\"", "\\\"", StringComparison.Ordinal)}\"{argument[quoted.Length..]}";
    }));
}
