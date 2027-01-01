using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace YTSubConverter.Shared.Util
{
    /// <summary>
    /// Minimal JSON reader (no external dependency): objects become Dictionary&lt;string, object&gt;, arrays
    /// List&lt;object&gt;, numbers double, plus string, bool and null.
    /// </summary>
    internal class JsonReader
    {
        private readonly string _text;
        private int _pos;

        private JsonReader(string text)
        {
            _text = text;
        }

        public static object Parse(string text)
        {
            JsonReader reader = new(text);
            reader.SkipWhitespace();
            if (reader._pos < text.Length && text[reader._pos] == '﻿')
                reader._pos++;

            object value = reader.ReadValue();
            reader.SkipWhitespace();
            if (reader._pos != text.Length)
                throw reader.Error("Unexpected data after the end");

            return value;
        }

        private object ReadValue()
        {
            SkipWhitespace();
            if (_pos >= _text.Length)
                throw Error("Unexpected end");

            char c = _text[_pos];
            switch (c)
            {
                case '{':
                    return ReadObject();

                case '[':
                    return ReadArray();

                case '"':
                    return ReadString();

                case 't':
                    Expect("true");
                    return true;

                case 'f':
                    Expect("false");
                    return false;

                case 'n':
                    Expect("null");
                    return null;

                default:
                    if (c == '-' || char.IsDigit(c))
                        return ReadNumber();

                    throw Error($"Unexpected character '{c}'");
            }
        }

        private Dictionary<string, object> ReadObject()
        {
            Dictionary<string, object> obj = new();
            _pos++;
            SkipWhitespace();
            if (Peek() == '}')
            {
                _pos++;
                return obj;
            }

            while (true)
            {
                SkipWhitespace();
                if (Peek() != '"')
                    throw Error("Expected a property name");

                string key = ReadString();
                SkipWhitespace();
                if (Peek() != ':')
                    throw Error("Expected ':'");

                _pos++;
                obj[key] = ReadValue();
                SkipWhitespace();
                char c = Peek();
                _pos++;
                if (c == '}')
                    return obj;

                if (c != ',')
                    throw Error("Expected ',' or '}'");
            }
        }

        private List<object> ReadArray()
        {
            List<object> list = [];
            _pos++;
            SkipWhitespace();
            if (Peek() == ']')
            {
                _pos++;
                return list;
            }

            while (true)
            {
                list.Add(ReadValue());
                SkipWhitespace();
                char c = Peek();
                _pos++;
                if (c == ']')
                    return list;

                if (c != ',')
                    throw Error("Expected ',' or ']'");
            }
        }

        private string ReadString()
        {
            _pos++;
            StringBuilder result = new();
            while (true)
            {
                if (_pos >= _text.Length)
                    throw Error("Unterminated string");

                char c = _text[_pos++];
                if (c == '"')
                    return result.ToString();

                if (c != '\\')
                {
                    result.Append(c);
                    continue;
                }

                if (_pos >= _text.Length)
                    throw Error("Unterminated string");

                char escaped = _text[_pos++];
                switch (escaped)
                {
                    case '"':
                    case '\\':
                    case '/':
                        result.Append(escaped);
                        break;

                    case 'b':
                        result.Append('\b');
                        break;

                    case 'f':
                        result.Append('\f');
                        break;

                    case 'n':
                        result.Append('\n');
                        break;

                    case 'r':
                        result.Append('\r');
                        break;

                    case 't':
                        result.Append('\t');
                        break;

                    case 'u':
                        if (_pos + 4 > _text.Length)
                            throw Error("Invalid \\u escape");

                        result.Append((char)int.Parse(_text.Substring(_pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        _pos += 4;
                        break;

                    default:
                        throw Error($"Invalid escape '\\{escaped}'");
                }
            }
        }

        private double ReadNumber()
        {
            int start = _pos;
            while (_pos < _text.Length && "+-0123456789.eE".IndexOf(_text[_pos]) >= 0)
            {
                _pos++;
            }

            if (!double.TryParse(_text.Substring(start, _pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                throw Error("Invalid number");

            return value;
        }

        private void Expect(string word)
        {
            if (string.CompareOrdinal(_text, _pos, word, 0, word.Length) != 0)
                throw Error($"Expected '{word}'");

            _pos += word.Length;
        }

        private char Peek()
        {
            return _pos < _text.Length ? _text[_pos] : '\0';
        }

        private void SkipWhitespace()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
            {
                _pos++;
            }
        }

        private FormatException Error(string message)
        {
            return new FormatException($"Invalid JSON at position {_pos}: {message}");
        }
    }
}
