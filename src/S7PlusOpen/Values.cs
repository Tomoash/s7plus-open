// s7plus-open - read-only S7CommPlus client. LGPL-3.0-or-later, see LICENSE.
using System;
using S7CommPlusDriver;

namespace S7PlusOpen
{
    /// <summary>PValue of the driver -> plain .NET value (no reflection, works with NativeAOT).</summary>
    public static class Values
    {
        public static object ToPlain(object v)
        {
            switch (v)
            {
                case null: return null;
                case ValueBool x: return x.GetValue();
                case ValueBoolArray x: return x.GetValue();
                case ValueUSInt x: return x.GetValue();
                case ValueUSIntArray x: return x.GetValue();
                case ValueUInt x: return x.GetValue();
                case ValueUIntArray x: return x.GetValue();
                case ValueUDInt x: return x.GetValue();
                case ValueUDIntArray x: return x.GetValue();
                case ValueULInt x: return x.GetValue();
                case ValueULIntArray x: return x.GetValue();
                case ValueSInt x: return x.GetValue();
                case ValueSIntArray x: return x.GetValue();
                case ValueInt x: return x.GetValue();
                case ValueIntArray x: return x.GetValue();
                case ValueDInt x: return x.GetValue();
                case ValueDIntArray x: return x.GetValue();
                case ValueLInt x: return x.GetValue();
                case ValueLIntArray x: return x.GetValue();
                case ValueByte x: return x.GetValue();
                case ValueByteArray x: return x.GetValue();
                case ValueWord x: return x.GetValue();
                case ValueWordArray x: return x.GetValue();
                case ValueDWord x: return x.GetValue();
                case ValueDWordArray x: return x.GetValue();
                case ValueLWord x: return x.GetValue();
                case ValueLWordArray x: return x.GetValue();
                case ValueReal x: return x.GetValue();
                case ValueRealArray x: return x.GetValue();
                case ValueLReal x: return x.GetValue();
                case ValueLRealArray x: return x.GetValue();
                case ValueTimestamp x: return x.GetValue();
                case ValueTimestampArray x: return x.GetValue();
                case ValueTimespan x: return x.GetValue();
                case ValueTimespanArray x: return x.GetValue();
                case ValueRID x: return x.GetValue();
                case ValueRIDArray x: return x.GetValue();
                case ValueAID x: return x.GetValue();
                case ValueAIDArray x: return x.GetValue();
                case ValueWString x: return x.GetValue();
                case ValueWStringArray x: return x.GetValue();
                case ValueBlob x: return x.GetValue();
                default: return null;
            }
        }

        public static string TypeName(object v)
        {
            return v == null ? null : v.GetType().Name;
        }

        /// <summary>Nanoseconds since 1970 (UTC) -> DateTime, null for 0.</summary>
        public static DateTime? FromUnixNs(object v)
        {
            ulong ns;
            switch (v)
            {
                case ulong u: ns = u; break;
                case long l when l > 0: ns = (ulong)l; break;
                default: return null;
            }
            if (ns == 0) return null;
            return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddTicks((long)(ns / 100));
        }

        static readonly System.Collections.Generic.Dictionary<uint, string> s_types = new System.Collections.Generic.Dictionary<uint, string>
        {
            { 0, "Void" },
            { 1, "Bool" },
            { 2, "Byte" },
            { 3, "Char" },
            { 4, "Word" },
            { 5, "Int" },
            { 6, "DWord" },
            { 7, "DInt" },
            { 8, "Real" },
            { 9, "Date" },
            { 10, "Time_Of_Day" },
            { 11, "Time" },
            { 12, "S5Time" },
            { 13, "S5Count" },
            { 14, "Date_And_Time" },
            { 15, "Internet_Time" },
            { 16, "Array" },
            { 17, "Struct" },
            { 18, "EndStruct" },
            { 19, "String" },
            { 20, "Pointer" },
            { 21, "MultiFB" },
            { 22, "Any" },
            { 23, "Block_FB" },
            { 24, "Block_FC" },
            { 25, "Block_DB" },
            { 26, "Block_SDB" },
            { 27, "MultiSFB" },
            { 28, "Counter" },
            { 29, "Timer" },
            { 30, "IEC_Counter" },
            { 31, "IEC_Timer" },
            { 32, "Block_SFB" },
            { 33, "Block_SFC" },
            { 34, "Block_CB" },
            { 35, "Block_SCB" },
            { 36, "Block_OB" },
            { 37, "Block_UDT" },
            { 38, "Offset" },
            { 39, "Block_SDT" },
            { 40, "BBool" },
            { 41, "Block_Ext" },
            { 48, "LReal" },
            { 49, "ULInt" },
            { 50, "LInt" },
            { 51, "LWord" },
            { 52, "USInt" },
            { 53, "UInt" },
            { 54, "UDInt" },
            { 55, "SInt" },
            { 56, "BCD8" },
            { 57, "BCD16" },
            { 58, "BCD32" },
            { 59, "BCD64" },
            { 60, "ARef" },
            { 61, "WChar" },
            { 62, "WString" },
            { 63, "Variant" },
            { 64, "LTime" },
            { 65, "LTime_Of_Day" },
            { 66, "LDT" },
            { 67, "DTL" },
            { 68, "IEC_LTimer" },
            { 69, "IEC_SCounter" },
            { 70, "IEC_DCounter" },
            { 71, "IEC_LCounter" },
            { 72, "IEC_UCounter" },
            { 73, "IEC_USCounter" },
            { 74, "IEC_UDCounter" },
            { 75, "IEC_ULCounter" },
            { 96, "Remote" },
            { 97, "ErrorStruct" },
            { 98, "NRef" },
            { 99, "VRef" },
            { 100, "FBTRef" },
            { 101, "CRef" },
            { 102, "VARef" },
            { 128, "AOM_Ident" },
            { 129, "Event_Any" },
            { 130, "Event_Att" },
            { 131, "Folder" },
            { 132, "AOM_AID" },
            { 133, "AOM_Link" },
            { 134, "Event_HwInt" },
            { 144, "Hw_Any" },
            { 145, "Hw_IoSystem" },
            { 146, "Hw_DpMaster" },
            { 147, "Hw_Device" },
            { 148, "Hw_DpSlave" },
            { 149, "Hw_Io" },
            { 150, "Hw_Module" },
            { 151, "Hw_SubModule" },
            { 152, "Hw_Hsc" },
            { 153, "Hw_Pwm" },
            { 154, "Hw_Pto" },
            { 155, "Hw_Interface" },
            { 156, "Hw_IEPort" },
            { 160, "OB_Any" },
            { 161, "OB_Delay" },
            { 162, "OB_Tod" },
            { 163, "OB_Cyclic" },
            { 164, "OB_Att" },
            { 168, "Conn_Any" },
            { 169, "Conn_Prg" },
            { 170, "Conn_Ouc" },
            { 171, "Conn_R_ID" },
            { 172, "HW_NR" },
            { 173, "Port" },
            { 174, "Rtm" },
            { 175, "Pip" },
            { 176, "C_Alarm" },
            { 177, "C_Alarm_S" },
            { 178, "C_Alarm_8" },
            { 179, "C_Alarm_8p" },
            { 180, "C_Alarm_T" },
            { 181, "C_Ar_Send" },
            { 182, "C_Notify" },
            { 183, "C_Notify_8p" },
            { 192, "OB_PCycle" },
            { 193, "OB_HwInt" },
            { 194, "OB_Comm" },
            { 195, "OB_Diag" },
            { 196, "OB_TimeError" },
            { 197, "OB_Startup" },
            { 200, "OpcUa_LocalizedText_Encoding_Mask" },
            { 201, "OpcUa_ByteString_Actual_Length" },
            { 208, "DB_Any" },
            { 209, "DB_WWW" },
            { 210, "DB_Dyn" },
            { 253, "Para" },
            { 254, "Label" },
            { 255, "Undefined" },
            { 256, "NotChosen" },
        };

        /// <summary>Name of an S7CommPlus soft data type (as listed in Softdatatype.cs of the driver).</summary>
        public static string SoftdatatypeName(uint t)
        {
            return s_types.TryGetValue(t, out string n) ? n : "Type" + t;
        }
    }
}
