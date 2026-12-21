// s7plus-open - S7CommPlus client. LGPL-3.0-or-later, see LICENSE.
using System;
using System.Collections.Generic;

namespace S7PlusOpen
{
    /// <summary>Error of the library or the CPU. Code = driver error code, Step = where the connect stopped.</summary>
    public class S7PlusException : Exception
    {
        public int Code { get; }
        public string Step { get; }

        public S7PlusException(string message, int code = 0, string step = null) : base(message)
        {
            Code = code;
            Step = step;
        }
    }

    /// <summary>Certificate the CPU presented in the TLS handshake.</summary>
    public class CertificateInfo
    {
        /// <summary>SHA-256 of the DER certificate, upper case hex with colons (as shown by certificate dialogs).</summary>
        public string Sha256;
        public byte[] Der;
        public string Subject;
        public string Issuer;
        public DateTime NotBefore;
        public DateTime NotAfter;
        public bool SelfSigned;
    }

    public class CpuState
    {
        /// <summary>"run", "stop" or "unknown".</summary>
        public string Mode;
        /// <summary>Raw value of the operating state attribute (CPUexecUnit 2168).</summary>
        public int Raw;
        /// <summary>True when the mapping of Raw has been checked on a real CPU (so far: RUN).</summary>
        public bool Verified;
    }

    /// <summary>Cycle times of the CPU in milliseconds.</summary>
    public class CycleTimes
    {
        public double ConfiguredMaxMs;
        public double ConfiguredMinMs;
        public double MeasuredMaxMs;
        public double MeasuredMinMs;
        public double LastMs;
    }

    public class BlockInfo
    {
        /// <summary>DB, FB, FC or OB.</summary>
        public string Type;
        public int Number;
        public string Name;
        /// <summary>Raw language code of the block (attribute 2523).</summary>
        public int LanguageCode;
        /// <summary>Last change of the code (UTC), null when the CPU does not report it.</summary>
        public DateTime? CodeChanged;
        /// <summary>Last change of the interface (UTC).</summary>
        public DateTime? InterfaceChanged;
        /// <summary>DB with standard (not optimized) access, from block attribute 2522; null for other blocks.</summary>
        public bool? StandardAccess;
        public uint Rid;
    }

    public class Variable
    {
        /// <summary>Full symbolic name, e.g. "MyDb.Struct.Member", "IArea.Start", "MArea.Flag".</summary>
        public string Name;
        /// <summary>Access sequence of S7CommPlus (hex ids separated by dots), e.g. "8A0E0001.A".</summary>
        public string Access;
        public uint Softdatatype;
        public string TypeName;
        public uint OptimizedOffset;
        public uint StandardOffset;
        public int StandardBit;
        /// <summary>The variable (or a struct it is in) is marked as not writable for HMI in the CPU program.</summary>
        public bool ReadOnly;
    }

    public class ReadResult
    {
        public string Name;
        public bool Ok;
        /// <summary>Error of this item (0 = none), or a short text in Error.</summary>
        public ulong ErrorCode;
        public string Error;
        public string TypeName;
        /// <summary>Plain .NET value (bool, integer, float, string, arrays) when the type allows it.</summary>
        public object Value;
        /// <summary>Value as text formatted for the PLC data type (strings, date and time, TIME...).</summary>
        public string Text;
    }

    public class WriteResult
    {
        public string Name;
        /// <summary>The CPU confirmed the value.</summary>
        public bool Ok;
        /// <summary>Error of the CPU for this item; 0 when the value was not sent at all (see Error).</summary>
        public ulong ErrorCode;
        public string Error;
    }

    public class Alarm
    {
        public ulong CpuAlarmId;
        public int AlarmDomain;
        public int MessageType;
        public int AllStatesInfo;
        public uint SequenceCounter;
        /// <summary>"coming" or "going" (last state change).</summary>
        public string State;
        public DateTime? Timestamp;
        public DateTime? AckTimestamp;
        public int Priority;
        public int AlarmClass;
        public int LanguageId;
        public string Text;
        public string Infotext;
        public List<string> AdditionalTexts = new List<string>();
        public List<string> AssociatedValues = new List<string>();
    }

    public class Comments
    {
        public uint Rid;
        /// <summary>XML with the comments of the variables (per language).</summary>
        public string LineCommentsXml;
        /// <summary>XML with the comment of the block (per language id).</summary>
        public string BlockCommentXml;
    }

    /// <summary>One attribute of a CPU object (read with ReadAttributes).</summary>
    public class AttributeValue
    {
        public uint Id;
        public bool Ok;
        public ulong ErrorCode;
        public string TypeName;
        public object Value;
        public string Text;
    }
}
