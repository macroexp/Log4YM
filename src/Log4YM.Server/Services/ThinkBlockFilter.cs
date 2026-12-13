using System.Text;

namespace Log4YM.Server.Services;

/// <summary>
/// Removes &lt;think&gt;…&lt;/think&gt; blocks that reasoning models (Qwen3, DeepSeek-R1 and others
/// served through OpenAI-compatible endpoints) put in their answer text.
/// Works on a stream: a tag split across chunks is held back until it can be decided.
/// </summary>
public sealed class ThinkBlockFilter
{
    private const string OpenTag = "<think>";
    private const string CloseTag = "</think>";

    private string _pending = string.Empty;
    private bool _inThink;
    private bool _trimLeading;

    /// <summary>Strips every think block from a complete text.</summary>
    public static string Strip(string text)
    {
        var filter = new ThinkBlockFilter();
        return filter.Push(text) + filter.Flush();
    }

    /// <summary>Takes the next chunk and returns the part that is safe to show.</summary>
    public string Push(string chunk)
    {
        var buffer = _pending + chunk;
        _pending = string.Empty;
        var output = new StringBuilder();

        while (buffer.Length > 0)
        {
            if (_inThink)
            {
                var close = buffer.IndexOf(CloseTag, StringComparison.OrdinalIgnoreCase);
                if (close < 0)
                {
                    // Discard the reasoning, keeping only a possible start of the close tag
                    _pending = TagPrefixAtEnd(buffer, CloseTag);
                    break;
                }

                buffer = buffer[(close + CloseTag.Length)..];
                _inThink = false;
                _trimLeading = true; // models put blank lines after </think>
                continue;
            }

            var open = buffer.IndexOf(OpenTag, StringComparison.OrdinalIgnoreCase);
            if (open < 0)
            {
                var held = TagPrefixAtEnd(buffer, OpenTag);
                Emit(output, buffer[..(buffer.Length - held.Length)]);
                _pending = held;
                break;
            }

            Emit(output, buffer[..open]);
            buffer = buffer[(open + OpenTag.Length)..];
            _inThink = true;
        }

        return output.ToString();
    }

    /// <summary>Returns any text held back at the end of the stream. An unclosed think block is dropped.</summary>
    public string Flush()
    {
        var output = new StringBuilder();
        if (!_inThink)
            Emit(output, _pending);
        _pending = string.Empty;
        return output.ToString();
    }

    private void Emit(StringBuilder output, string text)
    {
        if (_trimLeading)
        {
            text = text.TrimStart();
            if (text.Length == 0) return;
            _trimLeading = false;
        }
        output.Append(text);
    }

    /// <summary>The longest end of <paramref name="text"/> that could be the start of <paramref name="tag"/>.</summary>
    private static string TagPrefixAtEnd(string text, string tag)
    {
        for (var length = Math.Min(tag.Length - 1, text.Length); length > 0; length--)
        {
            if (text.EndsWith(tag[..length], StringComparison.OrdinalIgnoreCase))
                return text[^length..];
        }
        return string.Empty;
    }
}
