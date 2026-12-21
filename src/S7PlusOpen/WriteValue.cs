// s7plus-open - S7CommPlus client. LGPL-3.0-or-later, see LICENSE.
using System;
using System.Collections.Generic;
using System.Globalization;
using S7CommPlusDriver;
using S7CommPlusDriver.ClientApi;

namespace S7PlusOpen
{
    /// <summary>
    /// Plain value -> PValue of the driver for one variable. Nothing is rounded, cut or wrapped around: a value that
    /// does not fit the type of the variable is refused (FormatException / OverflowException with the reason).
    /// </summary>
    internal static class WriteValue
    {
        /// <summary>Types that can be written. The others (timers, counters, pointers, hardware ids ...) are refused.</summary>
        private static readonly HashSet<uint> s_writable = new HashSet<uint>
        {
            Softdatatype.S7COMMP_SOFTDATATYPE_BOOL, Softdatatype.S7COMMP_SOFTDATATYPE_BBOOL,
            Softdatatype.S7COMMP_SOFTDATATYPE_BYTE, Softdatatype.S7COMMP_SOFTDATATYPE_WORD,
            Softdatatype.S7COMMP_SOFTDATATYPE_DWORD, Softdatatype.S7COMMP_SOFTDATATYPE_LWORD,
            Softdatatype.S7COMMP_SOFTDATATYPE_USINT, Softdatatype.S7COMMP_SOFTDATATYPE_UINT,
            Softdatatype.S7COMMP_SOFTDATATYPE_UDINT, Softdatatype.S7COMMP_SOFTDATATYPE_ULINT,
            Softdatatype.S7COMMP_SOFTDATATYPE_SINT, Softdatatype.S7COMMP_SOFTDATATYPE_INT,
            Softdatatype.S7COMMP_SOFTDATATYPE_DINT, Softdatatype.S7COMMP_SOFTDATATYPE_LINT,
            Softdatatype.S7COMMP_SOFTDATATYPE_REAL, Softdatatype.S7COMMP_SOFTDATATYPE_LREAL,
            Softdatatype.S7COMMP_SOFTDATATYPE_CHAR, Softdatatype.S7COMMP_SOFTDATATYPE_WCHAR,
            Softdatatype.S7COMMP_SOFTDATATYPE_STRING, Softdatatype.S7COMMP_SOFTDATATYPE_WSTRING,
            Softdatatype.S7COMMP_SOFTDATATYPE_DATE, Softdatatype.S7COMMP_SOFTDATATYPE_TIMEOFDAY,
            Softdatatype.S7COMMP_SOFTDATATYPE_TIME, Softdatatype.S7COMMP_SOFTDATATYPE_LTIME,
            Softdatatype.S7COMMP_SOFTDATATYPE_LDT, Softdatatype.S7COMMP_SOFTDATATYPE_DTL,
        };

        public static bool Supported(uint softdatatype) { return s_writable.Contains(softdatatype); }

        /// <summary>
        /// The current value is needed first: the declared length of a string and the interface time stamp of a DTL
        /// are part of what is written.
        /// </summary>
        public static bool NeedsCurrent(uint softdatatype)
        {
            return softdatatype == Softdatatype.S7COMMP_SOFTDATATYPE_STRING
                || softdatatype == Softdatatype.S7COMMP_SOFTDATATYPE_WSTRING
                || softdatatype == Softdatatype.S7COMMP_SOFTDATATYPE_DTL;
        }

        public static PValue Convert(uint softdatatype, object value, object current)
        {
            switch (softdatatype)
            {
                case Softdatatype.S7COMMP_SOFTDATATYPE_BOOL:
                case Softdatatype.S7COMMP_SOFTDATATYPE_BBOOL:
                    return new ValueBool(Bool(value));
                case Softdatatype.S7COMMP_SOFTDATATYPE_BYTE: return new ValueByte((byte)Integer(value, 0, byte.MaxValue));
                case Softdatatype.S7COMMP_SOFTDATATYPE_WORD: return new ValueWord((ushort)Integer(value, 0, ushort.MaxValue));
                case Softdatatype.S7COMMP_SOFTDATATYPE_DWORD: return new ValueDWord((uint)Integer(value, 0, uint.MaxValue));
                case Softdatatype.S7COMMP_SOFTDATATYPE_LWORD: return new ValueLWord((ulong)Integer(value, 0, ulong.MaxValue));
                case Softdatatype.S7COMMP_SOFTDATATYPE_USINT: return new ValueUSInt((byte)Integer(value, 0, byte.MaxValue));
                case Softdatatype.S7COMMP_SOFTDATATYPE_UINT: return new ValueUInt((ushort)Integer(value, 0, ushort.MaxValue));
                case Softdatatype.S7COMMP_SOFTDATATYPE_UDINT: return new ValueUDInt((uint)Integer(value, 0, uint.MaxValue));
                case Softdatatype.S7COMMP_SOFTDATATYPE_ULINT: return new ValueULInt((ulong)Integer(value, 0, ulong.MaxValue));
                case Softdatatype.S7COMMP_SOFTDATATYPE_SINT: return new ValueSInt((sbyte)Integer(value, sbyte.MinValue, sbyte.MaxValue));
                case Softdatatype.S7COMMP_SOFTDATATYPE_INT: return new ValueInt((short)Integer(value, short.MinValue, short.MaxValue));
                case Softdatatype.S7COMMP_SOFTDATATYPE_DINT: return new ValueDInt((int)Integer(value, int.MinValue, int.MaxValue));
                case Softdatatype.S7COMMP_SOFTDATATYPE_LINT: return new ValueLInt((long)Integer(value, long.MinValue, long.MaxValue));
                case Softdatatype.S7COMMP_SOFTDATATYPE_REAL:
                {
                    double d = Number(value);
                    if (Math.Abs(d) > float.MaxValue) throw OutOfRange(value);
                    return new ValueReal((float)d);
                }
                case Softdatatype.S7COMMP_SOFTDATATYPE_LREAL: return new ValueLReal(Number(value));
                case Softdatatype.S7COMMP_SOFTDATATYPE_CHAR: return new ValueUSInt((byte)Character(value, 0xFF));
                case Softdatatype.S7COMMP_SOFTDATATYPE_WCHAR: return new ValueUInt(Character(value, 0xFFFF));
                case Softdatatype.S7COMMP_SOFTDATATYPE_STRING: return String(value, current);
                case Softdatatype.S7COMMP_SOFTDATATYPE_WSTRING: return WString(value, current);
                // raw numbers as Read returns them, dates also as ISO text
                case Softdatatype.S7COMMP_SOFTDATATYPE_DATE:
                    if (value is string ds)
                    {
                        var date = Iso(ds);
                        if (date.TimeOfDay != TimeSpan.Zero) throw new FormatException("a date without a time is expected");
                        return new ValueUInt((ushort)Integer((long)(date - new DateTime(1990, 1, 1)).TotalDays, 0, ushort.MaxValue));
                    }
                    return new ValueUInt((ushort)Integer(value, 0, ushort.MaxValue));                        // days since 1990-01-01
                case Softdatatype.S7COMMP_SOFTDATATYPE_TIMEOFDAY: return new ValueUDInt((uint)Integer(value, 0, 86399999));      // ms
                case Softdatatype.S7COMMP_SOFTDATATYPE_TIME: return new ValueDInt((int)Integer(value, int.MinValue, int.MaxValue)); // ms
                case Softdatatype.S7COMMP_SOFTDATATYPE_LTIME: return new ValueTimespan((long)Integer(value, long.MinValue, long.MaxValue)); // ns
                case Softdatatype.S7COMMP_SOFTDATATYPE_LDT:
                    if (value is string ls)
                    {
                        long ticks = (Iso(ls) - new DateTime(1970, 1, 1)).Ticks;
                        return new ValueTimestamp((ulong)Integer(ticks * 100m, 0, long.MaxValue));
                    }
                    return new ValueTimestamp((ulong)Integer(value, 0, long.MaxValue));                      // ns since 1970-01-01
                case Softdatatype.S7COMMP_SOFTDATATYPE_DTL:
                {
                    var tag = new PlcTagDTL("", new ItemAddress(), softdatatype);
                    tag.ProcessReadResult(current, 0);
                    if (tag.Quality != PlcTagQC.TAG_QUALITY_GOOD) throw new FormatException("the current value could not be read");
                    if (!(value is string text)) throw new FormatException("a date and time as ISO text is expected");
                    var t = Iso(text);
                    try { tag.Value = new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, t.Second); }
                    catch (ArgumentOutOfRangeException) { throw OutOfRange(value); }
                    tag.ValueNanosecond = (uint)(t.Ticks % TimeSpan.TicksPerSecond * 100);
                    return tag.GetWriteValue();
                }
                default: throw new FormatException("variables of the type " + Values.SoftdatatypeName(softdatatype) + " cannot be written");
            }
        }

        private static bool Bool(object v)
        {
            if (v is bool b) return b;
            decimal d = Integer(v, 0, 1);
            return d == 1;
        }

        private static decimal Integer(object v, decimal min, decimal max)
        {
            decimal d;
            switch (v)
            {
                case sbyte _: case byte _: case short _: case ushort _: case int _: case uint _: case long _: case ulong _:
                case decimal _:
                    d = System.Convert.ToDecimal(v, CultureInfo.InvariantCulture);
                    break;
                case float _: case double _:
                    double f = System.Convert.ToDouble(v, CultureInfo.InvariantCulture);
                    if (double.IsNaN(f) || Math.Abs(f) > 1e19) throw OutOfRange(v);
                    // above 2^53 a floating point number no longer says which whole number is meant
                    if (Math.Floor(f) != f || Math.Abs(f) > 9007199254740992.0) throw new FormatException("a whole number is expected, not " + Text(v));
                    d = (decimal)f;
                    break;
                default: throw new FormatException("a number is expected");
            }
            if (d != Math.Floor(d)) throw new FormatException("a whole number is expected, not " + Text(v));
            if (d < min || d > max) throw OutOfRange(v);
            return d;
        }

        private static double Number(object v)
        {
            if (v == null || v is bool || v is string || v is char || !(v is IConvertible)) throw new FormatException("a number is expected");
            double d = System.Convert.ToDouble(v, CultureInfo.InvariantCulture);
            if (double.IsNaN(d) || double.IsInfinity(d)) throw OutOfRange(v);
            return d;
        }

        private static ushort Character(object v, int max)
        {
            string s = v is char c ? c.ToString() : v as string;
            if (s == null || s.Length != 1) throw new FormatException("a single character is expected");
            if (s[0] > max) throw new FormatException("the character is not available in this type");
            return s[0];
        }

        private static PValue String(object v, object current)
        {
            string s = v as string ?? throw new FormatException("a text is expected");
            byte[] now = (current as ValueUSIntArray)?.GetValue();
            if (now == null || now.Length < 2) throw new FormatException("the length of the text could not be read");
            if (s.Length > now[0]) throw new FormatException("the text is longer than " + now[0] + " characters");
            foreach (char c in s) if (c > 0xFF) throw new FormatException("the text has characters that STRING cannot hold (use WSTRING)");
            return new PlcTagString("", new ItemAddress(), Softdatatype.S7COMMP_SOFTDATATYPE_STRING, now[0]) { Value = s }.GetWriteValue();
        }

        private static PValue WString(object v, object current)
        {
            string s = v as string ?? throw new FormatException("a text is expected");
            ushort[] now = (current as ValueUIntArray)?.GetValue();
            if (now == null || now.Length < 2) throw new FormatException("the length of the text could not be read");
            if (s.Length > now[0]) throw new FormatException("the text is longer than " + now[0] + " characters");
            return new PlcTagWString("", new ItemAddress(), Softdatatype.S7COMMP_SOFTDATATYPE_WSTRING, now[0]) { Value = s }.GetWriteValue();
        }

        /// <summary>ISO text without a time zone: a PLC keeps local or system time as the program defines it, nothing is converted.</summary>
        private static DateTime Iso(string s)
        {
            string[] formats = { "yyyy-MM-dd", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-ddTHH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF" };
            if (!DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime t))
                throw new FormatException("a date as yyyy-MM-dd or yyyy-MM-ddTHH:mm:ss (without a time zone) is expected");
            return t;
        }

        private static string Text(object v) { return System.Convert.ToString(v, CultureInfo.InvariantCulture); }

        private static OverflowException OutOfRange(object v) { return new OverflowException("the value " + Text(v) + " is out of range for this type"); }
    }
}
