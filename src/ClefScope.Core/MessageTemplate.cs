using System.Text;

namespace ClefScope.Core;

/// <summary>Minimal renderer for Serilog/MEL message templates: "{Name}", "{@Name}", "{$Name}", "{Name:format}", "{{" and "}}".</summary>
public static class MessageTemplate
{
    public static string Render(string template, IReadOnlyDictionary<string, string> properties)
    {
        var sb = new StringBuilder(template.Length + 32);
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if (c == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{')
                {
                    sb.Append('{');
                    i++;
                    continue;
                }

                var end = template.IndexOf('}', i + 1);
                if (end < 0)
                {
                    sb.Append(template, i, template.Length - i);
                    break;
                }

                var token = template.Substring(i + 1, end - i - 1);
                var name = token.TrimStart('@', '$');
                var cut = name.IndexOfAny([':', ',']);
                if (cut >= 0)
                {
                    name = name[..cut];
                }

                sb.Append(properties.TryGetValue(name, out var value) ? value : "{" + token + "}");
                i = end;
            }
            else if (c == '}' && i + 1 < template.Length && template[i + 1] == '}')
            {
                sb.Append('}');
                i++;
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }
}
