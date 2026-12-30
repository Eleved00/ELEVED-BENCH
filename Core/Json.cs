using System.Globalization;
using System.IO;
using System.Text;

namespace ElevedBench.Core;

public sealed class JsonException(string message) : Exception(message);

internal enum JsonToken { None, StartObject, EndObject, StartArray, EndArray, PropertyName, String, Number, True, False, Null }

/// <summary>Small forward-only JSON reader over UTF-8 bytes.</summary>
internal sealed unsafe class JsonReader(byte[] data)
{
    private readonly List<bool> _objects = []; // one entry for every open container: true = object
    private int _at = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
    private int _start, _end;
    private bool _escaped, _afterName;

    public JsonToken Token { get; private set; }

    public bool Read()
    {
        if (Token != JsonToken.None && _objects.Count == 0) return false;
        byte c = Next();
        bool first = Token is JsonToken.None or JsonToken.StartObject or JsonToken.StartArray, inObject = _objects.Count > 0 && _objects[_objects.Count - 1];
        if (!_afterName && (c == '}' || c == ']') && _objects.Count > 0)
        {
            if (inObject != (c == '}')) throw Bad();
            _at++;
            _objects.RemoveAt(_objects.Count - 1);
            Token = inObject ? JsonToken.EndObject : JsonToken.EndArray;
            return true;
        }
        if (!_afterName && !first)
        {
            if (c != ',') throw Bad();
            _at++;
            c = Next();
        }
        if (inObject && !_afterName)
        {
            if (c != '"') throw Bad();
            Text();
            if (Next() != ':') throw Bad();
            _at++;
            _afterName = true;
            Token = JsonToken.PropertyName;
            return true;
        }
        _afterName = false;
        switch (c)
        {
            case (byte)'{': _at++; _objects.Add(true); Token = JsonToken.StartObject; break;
            case (byte)'[': _at++; _objects.Add(false); Token = JsonToken.StartArray; break;
            case (byte)'"': Text(); Token = JsonToken.String; break;
            case (byte)'t': Word("true"); Token = JsonToken.True; break;
            case (byte)'f': Word("false"); Token = JsonToken.False; break;
            case (byte)'n': Word("null"); Token = JsonToken.Null; break;
            default:
                if (c != '-' && (uint)(c - '0') > 9) throw Bad();
                _start = _at;
                while (_at < data.Length && (data[_at] is (byte)'-' or (byte)'+' or (byte)'.' or (byte)'e' or (byte)'E' || (uint)(data[_at] - '0') <= 9)) _at++;
                if (_at == data.Length && _objects.Count > 0) throw Bad(); // cut in the middle
                _end = _at;
                Token = JsonToken.Number;
                break;
        }
        return true;
    }

    /// <summary>Skips the value after a property name, or the container that was just opened.</summary>
    public void Skip()
    {
        if (Token == JsonToken.PropertyName) Read();
        if (Token is not (JsonToken.StartObject or JsonToken.StartArray)) return;
        int depth = _objects.Count;
        while (_objects.Count >= depth) Read();
    }

    public bool Is(string ascii)
    {
        if (_escaped) return GetString() == ascii;
        if (_end - _start != ascii.Length) return false;
        for (int i = 0; i < ascii.Length; i++) if (data[_start + i] != ascii[i]) return false;
        return true;
    }

    public double GetDouble()
    {
        int n = _end - _start;
        if (n > 500) throw Bad();
        char* text = stackalloc char[n];
        for (int i = 0; i < n; i++) text[i] = (char)data[_start + i];
        return Num.Plain(text, n, out double v) ? v : throw Bad();
    }

    public string GetString()
    {
        string s = Encoding.UTF8.GetString(data, _start, _end - _start);
        if (!_escaped) return s;
        var b = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\') { b.Append(s[i]); continue; }
            char c = s[++i];
            if (c == 'u')
            {
                if (i + 4 >= s.Length || !ushort.TryParse(s.Substring(i + 1, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort u)) throw Bad();
                b.Append((char)u);
                i += 4;
            }
            else b.Append(c switch { 'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', 'f' => '\f', '"' or '\\' or '/' => c, _ => throw Bad() });
        }
        return b.ToString();
    }

    private byte Next()
    {
        while (_at < data.Length && data[_at] is (byte)' ' or (byte)'\n' or (byte)'\r' or (byte)'\t') _at++;
        return _at < data.Length ? data[_at] : throw Bad();
    }

    private void Text()
    {
        _start = ++_at;
        _escaped = false;
        while (_at < data.Length && data[_at] != '"')
        {
            if (data[_at] == '\\') { _escaped = true; _at++; }
            _at++;
        }
        if (_at >= data.Length) throw Bad();
        _end = _at++;
    }

    private void Word(string word)
    {
        if (_at + word.Length > data.Length) throw Bad();
        foreach (char c in word) if (data[_at++] != c) throw Bad();
    }

    private JsonException Bad() => new($"Invalid JSON near byte {_at}");
}

/// <summary>Small compact JSON writer.</summary>
internal sealed class JsonWriter(TextWriter output) : IDisposable
{
    private bool _comma;

    public void WriteStartObject(string? name = null) => Open(name, '{');
    public void WriteStartArray(string? name = null) => Open(name, '[');
    public void WriteEndObject() => Close('}');
    public void WriteEndArray() => Close(']');
    public void WriteString(string name, string value) { Name(name); Quote(value); _comma = true; }
    public void WriteStringValue(string value) { Name(null); Quote(value); _comma = true; }
    public void WriteNumber(string name, double value) { Name(name); output.Write(Num.Format(value)); _comma = true; }
    public void WriteNumberValue(double value) => Raw(null, Num.Format(value));
    public void WriteNumberValue(int value) => Raw(null, value.ToString(CultureInfo.InvariantCulture));
    public void WriteBoolean(string name, bool value) => Raw(name, value ? "true" : "false");
    public void WriteBooleanValue(bool value) => Raw(null, value ? "true" : "false");
    public void WriteNull(string name) => Raw(name, "null");
    public void Dispose() => output.Dispose();

    private void Raw(string? name, string text) { Name(name); output.Write(text); _comma = true; }
    private void Open(string? name, char c) { Name(name); output.Write(c); _comma = false; }
    private void Close(char c) { output.Write(c); _comma = true; }

    private void Name(string? name)
    {
        if (_comma) output.Write(',');
        if (name == null) return;
        Quote(name);
        output.Write(':');
    }

    private void Quote(string s)
    {
        output.Write('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '"': output.Write("\\\""); break;
                case '\\': output.Write("\\\\"); break;
                case '\n': output.Write("\\n"); break;
                case '\r': output.Write("\\r"); break;
                case '\t': output.Write("\\t"); break;
                case '\b': output.Write("\\b"); break;
                case '\f': output.Write("\\f"); break;
                default: if (c < ' ' || char.IsSurrogate(c)) { output.Write("\\u"); output.Write(((int)c).ToString("X4")); } else output.Write(c); break;
            }
        }
        output.Write('"');
    }
}
