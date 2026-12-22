#region License
/******************************************************************************
 * S7CommPlusDriver
 * 
 * Based on Snap7 (Sharp7.cs) by Davide Nardella licensed under LGPL
 *
 /****************************************************************************/
#endregion

using OpenSsl;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace S7CommPlusDriver
{
	// Teilweise basierend auf Snap7 (Sharp7.cs) von Davide Nardella
	// |  Sharp7 is free software: you can redistribute it and/or modify              |
	// |  it under the terms of the Lesser GNU General Public License as published by |
	// |  the Free Software Foundation, either version 3 of the License, or           |
	// |  (at your option) any later version.                                         |
	public class S7Client : OpenSSLConnector.IConnectorCallback
	{
		#region [Constants and TypeDefs]

		public int _LastError = 0;

		#endregion

		#region [S7 Telegrams]

		// ISO Connection Request telegram (contains also ISO Header and COTP Header)
		byte[] ISO_CR = {
			// TPKT (RFC1006 Header)
			0x03, // RFC 1006 ID (3) 
			0x00, // Reserved, always 0
			0x00, // High part of packet lenght (entire frame, payload and TPDU included)
			0x24, // Low part of packet lenght (entire frame, payload and TPDU included)
			// COTP (ISO 8073 Header)
			0x1f, // PDU Size Length
			0xE0, // CR - Connection Request ID
			0x00, // Dst Reference HI
			0x00, // Dst Reference LO
			0x00, // Src Reference HI
			0x01, // Src Reference LO
			0x00, // Class + Options Flags
			0xC0, // PDU Max Length ID
			0x01, // PDU Max Length HI
			0x0A, // PDU Max Length LO
			0xC1, // Src TSAP Identifier
			0x02, // Src TSAP Length (2 bytes)
			0x01, // Src TSAP HI (will be overwritten)
			0x00, // Src TSAP LO (will be overwritten)
			0xC2, // Dst TSAP Identifier
			0x10, // Dst TSAP Length (16 bytes)
			// Ab hier TSAP ID (String)
			// SIMATIC-ROOT-HMI
		};

		// TPKT + ISO COTP Header (Connection Oriented Transport Protocol)
		byte[] TPKT_ISO = { // 7 bytes
			0x03,0x00,
			0x00,0x1f,      // Telegram Length (Data Size + 31 or 35)
			0x02,0xf0,0x80  // COTP (see above for info)
		};

		#endregion

		#region S7commPlus

		bool m_SslActive = false;
		Thread m_runThread;
		bool m_runThread_DoStop;
		IntPtr m_ptr_ssl_method;
		IntPtr m_ptr_ctx;
		OpenSSLConnector m_sslconn;

		DateTime m_DateTimeStarted;
		Native.SSL_CTX_keylog_cb_func m_keylog_cb;

		// OpenSSL möchte Daten auf den Socket aussenden.
		public void WriteData(byte[] pData, int dataLength)
		{
			// SSL fordert Daten zum Absenden an
			// BA: upstream sent everything in one ISO packet ("TODO: Fragmentierung hier?"). A TLS flight larger than the
			// TPDU size asked for in the connection request (1024) is never answered by the CPU - e.g. the ClientHello of
			// OpenSSL 3.5 with its post-quantum key share (about 1450 bytes). Large flights are cut into several data
			// TPDUs; only the last one carries the end-of-TSDU flag.
			int offset = 0;
			do
			{
				int chunk = Math.Min(dataLength - offset, IsoPayloadMax);
				byte[] sendData = new byte[chunk];
				Array.Copy(pData, offset, sendData, 0, chunk);
				offset += chunk;
				if (chunk > MaxTlsPacket)
					MaxTlsPacket = chunk;
				SendIsoPacket(sendData, offset >= dataLength);
			}
			while (offset < dataLength && _LastError == 0);
		}

		// OpenSSL meldet fertige Daten (decrypted) zum einlesen
		public void OnDataAvailable()
		{
			// Netzwerk meldet eintreffende Daten
			byte[] buf = new byte[8192];
			int bytesRead = m_sslconn.Receive(ref buf, buf.Length);
			// Console.WriteLine("S7Client - OpenSSL OnDataAvailable: bytesRead=" + bytesRead);
			byte[] readData = new byte[bytesRead];
			Array.Copy(buf, readData, bytesRead);
			OnDataReceived?.Invoke(readData, bytesRead);
		}

		// OpenSSL Key Callback Funktion. Gibt die ausgehandelden privaten Schlüssel aus. Kann beispielsweise
		// in eine Wireshark Aufzeichnung eingefügt werden um dort die TLS Kommunikation zu entschlüsseln.
		// BA: the TLS secrets are written ONLY when KeyLogFile is set (protocol debugging). Whoever has that file
		// can decrypt the whole session, so it is off by default.
		public string KeyLogFile = null;

		public void SSL_CTX_keylog_cb(IntPtr ssl, string line)
		{
			string filename = KeyLogFile;
			if (string.IsNullOrEmpty(filename))
			{
				return;
			}
			StreamWriter file = new StreamWriter(filename, append: true);
			file.WriteLine(line);
			file.Close();
		}

		// BA: DER encoded certificate of the PLC (null until the TLS handshake has finished)
		public byte[] GetPeerCertificateDer()
		{
			if (m_sslconn == null) return null;
			return m_sslconn.GetPeerCertificateDer();
		}

		// Startet OpenSSL und aktiviert ab jetzt TLS
		public int SslActivate()
		{
			int ret;
			try
			{
				ret = Native.OPENSSL_init_ssl(0, IntPtr.Zero); // returns 1 on success or 0 on error
				if (ret != 1) 
                {
					return S7Consts.errOpenSSL;
				}
				m_ptr_ssl_method = Native.ExpectNonNull(Native.TLS_client_method());
				m_ptr_ctx = Native.ExpectNonNull(Native.SSL_CTX_new(m_ptr_ssl_method));
				// TLS 1.3 forcieren, da wegen TLS on IsoOnTCP bekannt sein muss, um wie viele Bytes sich die verschlüsselten
				// Daten verlängern um die Pakete auf S7CommPlus-Ebene entsprechend zu fragmentieren.
				// Die Verlängerung geschieht z.B. durch Padding und HMAC. Bei TLS 1.3 existiert mit GCM kein Padding und verlängert sich immer
				// um 16 Bytes. Da auch TLS_CHACHA20_POLY1305_SHA256 zu den TLS 1.3  CipherSuite zählt, explizit die anderen setzen.
				Native.SSL_CTX_ctrl(m_ptr_ctx, Native.SSL_CTRL_SET_MIN_PROTO_VERSION, Native.TLS1_3_VERSION, IntPtr.Zero);
				ret = Native.SSL_CTX_set_ciphersuites(m_ptr_ctx, "TLS_AES_256_GCM_SHA384:TLS_AES_128_GCM_SHA256");
				if (ret != 1)
                {
					return S7Consts.errOpenSSL;
				}
				// BA: classic key exchange groups only. OpenSSL 3.5 otherwise adds a post-quantum key share (X25519MLKEM768)
				// and the ClientHello grows from about 250 to about 1450 bytes - more than one TPDU (see WriteData).
				if (!string.IsNullOrEmpty(TlsGroups))
				{
					IntPtr groups = Marshal.StringToHGlobalAnsi(TlsGroups);
					try
					{
						if (Native.SSL_CTX_ctrl(m_ptr_ctx, Native.SSL_CTRL_SET_GROUPS_LIST, 0, groups) != 1)
							return S7Consts.errOpenSSL;
					}
					finally
					{
						Marshal.FreeHGlobal(groups);
					}
				}
				m_sslconn = new OpenSSLConnector(m_ptr_ctx, this);
				m_sslconn.ExpectConnect();

				// Keylog callback setzen (BA: nur wenn ausdrücklich eine Datei verlangt wurde)
				if (!string.IsNullOrEmpty(KeyLogFile))
				{
					m_keylog_cb = new Native.SSL_CTX_keylog_cb_func(SSL_CTX_keylog_cb);
					Native.SSL_CTX_set_keylog_callback(m_ptr_ctx, m_keylog_cb);
				}

				m_SslActive = true;
			} 
			catch
            {
				return S7Consts.errOpenSSL;
			}
			return 0;
		}

		// Deaktiviert TLS
		public void SslDeactivate()
		{
			m_SslActive = false;
			SslFree();
		}

		// BA: upstream never freed the SSL_CTX (about 14 kB for every connect); the SSL object waited for the garbage collector.
		private void SslFree()
		{
			m_sslconn?.Dispose();
			if (m_ptr_ctx != IntPtr.Zero)
			{
				Native.SSL_CTX_free(m_ptr_ctx);
				m_ptr_ctx = IntPtr.Zero;
			}
		}
		#endregion

		private void StartThread()
		{
			m_runThread_DoStop = false;
			// BA: background - a connection that was not closed must not keep the program from ending
			m_runThread = new Thread(RunThread) { IsBackground = true, Name = "S7CommPlus receive" };
			m_runThread.Start();
		}

		// BA: nobody can catch an exception of this thread, .NET ends the whole process then. Data that is no valid
		// S7CommPlus (another device behind the address, a disturbed connection) must only end this connection.
		private void RunThread()
		{
			int error;
			try
			{
				error = ReceiveLoop();
			}
			catch (Exception e)
			{
				DriverLog.WriteLine("S7Client - RunThread: invalid data, the connection is closed: " + e);
				error = S7Consts.errIsoInvalidPDU;
			}
			if (error != 0 && !m_runThread_DoStop)
			{
				Socket.Close();
				OnReceiveFailed?.Invoke(error);
			}
		}

		/// <summary>
		/// BA: the receive thread has ended because of an error (S7Consts), the connection is closed. Called from the
		/// receive thread; not called after Disconnect().
		/// </summary>
		public Action<int> OnReceiveFailed;

		// Der Task der kontinuierlich ausgeführt wird
		private int ReceiveLoop()
		{
			int Length;
			while (!m_runThread_DoStop)
			{
				// Versuchen zu lesen
				Length = RecvIsoPacket();
				// BA: closed (by the PLC or after a failed send) - without this the loop would run at full speed
				if (Length == 0 && !Connected)
					return S7Consts.errTCPDataReceive;
				// TODO: Hier nur den Payload zurückgeben
				if (Length > 0) {
					byte[] Buffer = new byte[Length - TPKT_ISO.Length];
					Array.Copy(PDU, TPKT_ISO.Length, Buffer, 0, Length - TPKT_ISO.Length);
					int Size = Length - TPKT_ISO.Length;
					if (m_SslActive)
					{
						// Durch SSL eingelesene Daten an SSL weiterleiten
						m_sslconn.ReadCompleted(Buffer, Size);
					} else {
						// Wenn etwas gelesen werden konnte, Client benachrichtigen
						OnDataReceived?.Invoke(Buffer, Size);
					}
				}
			}
			return 0;
		}

		public _OnDataReceived OnDataReceived;
		public delegate void _OnDataReceived(byte[] PDU, int len);

		#region [Internals]

		// Defaults
		private static int ISOTCP = 102; // ISOTCP Port
		private static int MinPduSizeToRequest = 240;
		private static int MaxPduSizeToRequest = 960;
		private static int DefaultTimeout = 2000;
		private static int IsoHSize = 7; // TPKT+COTP Header Size
		// BA: user data of one data TPDU. The connection request asks for a TPDU size of 1024 bytes.
		private const int IsoPayloadMax = 1024 - 7;
		/// <summary>BA: key exchange groups offered in the TLS ClientHello (OpenSSL group list); empty = OpenSSL default.</summary>
		public string TlsGroups = "X25519:P-256:P-384:P-521";
		/// <summary>BA: largest piece of TLS data sent in one ISO packet (diagnostics).</summary>
		public int MaxTlsPacket = 0;

		// Properties
		private int _PDULength = 0;
		private int _PduSizeRequested = 480;
		private int _PLCPort = ISOTCP;
		private int _RecvTimeout = DefaultTimeout;
		private int _SendTimeout = DefaultTimeout;
		private int _ConnTimeout = DefaultTimeout;

		// Privates
		private string IPAddress;
		private byte LocalTSAP_HI;
		private byte LocalTSAP_LO;
		private byte[] RemoteTSAP_S;
		private byte LastPDUType;
		private byte[] PDU = new byte[2048];
		private MsgSocket Socket = null;
		// BA: result of receiving. The receive thread runs while the caller sends; with one common _LastError the end of a
		// send could hide a receive timeout and the old content of PDU was taken for a new packet.
		private int m_RecvError = 0;
		private int Time_ms = 0;

		private void CreateSocket()
		{
			try
			{
				Socket = new MsgSocket();
				Socket.ConnectTimeout = _ConnTimeout;
				Socket.ReadTimeout = _RecvTimeout;
				Socket.WriteTimeout = _SendTimeout;
			}
			catch
			{
			}
		}

		private int TCPConnect()
		{
			if (_LastError == 0)
				try
				{
					_LastError = Socket.Connect(IPAddress, _PLCPort);
				}
				catch
				{
					_LastError = S7Consts.errTCPConnectionFailed;
				}
			return _LastError;
		}

		private void RecvPacket(byte[] Buffer, int Start, int Size)
		{
			if (Connected)
				m_RecvError = Socket.Receive(Buffer, Start, Size);
			else
				m_RecvError = S7Consts.errTCPNotConnected;
		}

		private void SendPacket(byte[] Buffer, int Len)
		{
			_LastError = Socket.Send(Buffer, Len);
		}

		private void SendPacket(byte[] Buffer)
		{
			if (Connected)
				SendPacket(Buffer, Buffer.Length);
			else
				_LastError = S7Consts.errTCPNotConnected;
		}

		public void Send(byte[] Buffer)
		{
			if (m_SslActive)
			{
				m_sslconn.Write(Buffer, Buffer.Length);
			}
			else
			{
				SendIsoPacket(Buffer);
			}
		}

		private int SendIsoPacket(byte[] Buffer, bool last = true)
		{
			// Packt die zu sendenden Daten in den Iso-Header ein.
			// BA: own buffer - upstream built the packet in PDU, which the receive thread fills at the same time.
			// "last" = end of TSDU (COTP EOT bit); false for all but the last part of a fragmented TLS flight.
			int Size = Buffer.Length;
			_LastError = 0;

			byte[] packet = new byte[TPKT_ISO.Length + Size];
			Array.Copy(TPKT_ISO, 0, packet, 0, TPKT_ISO.Length);
			SetWordAt(packet, 2, (ushort)(Size + TPKT_ISO.Length));
			if (!last)
				packet[6] = 0x00;
			Array.Copy(Buffer, 0, packet, TPKT_ISO.Length, Size);
			SendPacket(packet, packet.Length);

			return _LastError;
		}

		private UInt16 GetWordAt(byte[] Buffer, int Pos)
		{
			return (UInt16)((Buffer[Pos] << 8) | Buffer[Pos + 1]);
		}

		private void SetWordAt(byte[] Buffer, int Pos, UInt16 Value)
		{
			Buffer[Pos] = (byte)(Value >> 8);
			Buffer[Pos + 1] = (byte)(Value & 0x00FF);
		}

		private int RecvIsoPacket()
		{
			Boolean Done = false;
			int Size = 0;
			m_RecvError = 0;
			while ((m_RecvError == 0) && !Done)
			{
				// Get TPKT (4 bytes)
				RecvPacket(PDU, 0, 4);
				if (m_RecvError == 0)
				{
					Size = GetWordAt(PDU, 2);
					// Check 0 bytes Data Packet (only TPKT+COTP = 7 bytes)
					if (Size == IsoHSize)
						RecvPacket(PDU, 4, 3); // Skip remaining 3 bytes and Done is still false
					else
					{
						// TODO: Größe korrekt prüfen
						//if ((Size > _PduSizeRequested + IsoHSize) || (Size < MinPduSize))
						//	m_RecvError = S7Consts.errIsoInvalidPDU;
						//else
							Done = true; // a valid Length !=7 && >16 && <247
					}
				}
			}
			if (m_RecvError == 0)
			{
				RecvPacket(PDU, 4, 3); // Skip remaining 3 COTP bytes
				LastPDUType = PDU[5];   // Stores PDU Type, we need it 
										// Receives the S7 Payload          
				RecvPacket(PDU, 7, Size - IsoHSize);
			}
			if (m_RecvError == 0)
				return Size;
			else
				return 0;
		}

		private int ISOConnect()
		{
			int Size;
			byte[] isocon = new byte[ISO_CR.Length + RemoteTSAP_S.Length];
			ISO_CR[16] = LocalTSAP_HI;
			ISO_CR[17] = LocalTSAP_LO;

			ISO_CR[3] = (byte)(20 + RemoteTSAP_S.Length);
			ISO_CR[4] = (byte)(15 + RemoteTSAP_S.Length);
			ISO_CR[19] = (byte)RemoteTSAP_S.Length;

			Array.Copy(ISO_CR, isocon, 20);
			Array.Copy(RemoteTSAP_S, 0, isocon, 20, RemoteTSAP_S.Length);

			// Sends the connection request telegram      
			SendPacket(isocon);
			if (_LastError == 0)
			{
				// Gets the reply (if any)
				Size = RecvIsoPacket();
				_LastError = m_RecvError;
				if (_LastError == 0)
				{
					if (Size == 36)
					{
						if (LastPDUType != (byte)0xD0) // 0xD0 = CC Connection confirm
							_LastError = S7Consts.errIsoConnect;
					}
					else
						_LastError = S7Consts.errIsoInvalidPDU;
				}
			}
			return _LastError;
		}

		public byte[] getOMSExporterSecret()
		{
			if (m_sslconn == null) return null;
			return m_sslconn.getOMSExporterSecret();
		}

		#endregion

		#region [Class Control]

		public S7Client()
		{
			m_DateTimeStarted = DateTime.Now;
			CreateSocket();
		}

		~S7Client()
		{
			Disconnect();
		}

		public int Connect()
		{
			_LastError = 0;
			Time_ms = 0;
			int Elapsed = Environment.TickCount;
			if (!Connected)
			{
				TCPConnect(); // First stage : TCP Connection
				if (_LastError == 0)
				{
					ISOConnect(); // Second stage : ISOTCP (ISO 8073) Connection
					if (_LastError == 0)
					{
						//	_LastError = S7P_InitSSLRequest(); // Third stage : Init SSL Request
						StartThread();
					}
				}
			}
			if (_LastError != 0)
				Disconnect();
			else
				Time_ms = Environment.TickCount - Elapsed;

			return _LastError;
		}

		public int SetConnectionParams(string Address, ushort LocalTSAP, byte[] RemoteTSAP)
		{
			int LocTSAP = LocalTSAP & 0x0000FFFF;
			IPAddress = Address;
			LocalTSAP_HI = (byte)(LocTSAP >> 8);
			LocalTSAP_LO = (byte)(LocTSAP & 0x00FF);

			RemoteTSAP_S = new byte[RemoteTSAP.Length];
			Array.Copy(RemoteTSAP, RemoteTSAP_S, RemoteTSAP.Length);

			return 0;
		}

		public int Disconnect()
		{
			m_runThread_DoStop = true;
			// BA: close first - the receive thread then ends at once instead of waiting for its read timeout (2 s)
			Socket.Close();
			m_runThread?.Join();
			SslFree();      // only now, the receive thread used it

			return 0;
		}

		public int GetParam(Int32 ParamNumber, ref int Value)
		{
			int Result = 0;
			switch (ParamNumber)
			{
				case S7Consts.p_u16_RemotePort:
					{
						Value = PLCPort;
						break;
					}
				case S7Consts.p_i32_PingTimeout:
					{
						Value = ConnTimeout;
						break;
					}
				case S7Consts.p_i32_SendTimeout:
					{
						Value = SendTimeout;
						break;
					}
				case S7Consts.p_i32_RecvTimeout:
					{
						Value = RecvTimeout;
						break;
					}
				case S7Consts.p_i32_PDURequest:
					{
						Value = PduSizeRequested;
						break;
					}
				default:
					{
						Result = S7Consts.errCliInvalidParamNumber;
						break;
					}
			}
			return Result;
		}

		// Set Properties for compatibility with Snap7.net.cs
		public int SetParam(Int32 ParamNumber, ref int Value)
		{
			int Result = 0;
			switch (ParamNumber)
			{
				case S7Consts.p_u16_RemotePort:
					{
						PLCPort = Value;
						break;
					}
				case S7Consts.p_i32_PingTimeout:
					{
						ConnTimeout = Value;
						break;
					}
				case S7Consts.p_i32_SendTimeout:
					{
						SendTimeout = Value;
						break;
					}
				case S7Consts.p_i32_RecvTimeout:
					{
						RecvTimeout = Value;
						break;
					}
				case S7Consts.p_i32_PDURequest:
					{
						PduSizeRequested = Value;
						break;
					}
				default:
					{
						Result = S7Consts.errCliInvalidParamNumber;
						break;
					}
			}
			return Result;
		}

		#endregion

		#region [Info Functions / Properties]

		public static string ErrorText(int Error)
		{
			switch (Error)
			{
				case 0: return "OK";
				case S7Consts.errTCPSocketCreation: return "SYS : Error creating the Socket";
				case S7Consts.errTCPConnectionTimeout: return "TCP : Connection Timeout";
				case S7Consts.errTCPConnectionFailed: return "TCP : Connection Error";
				case S7Consts.errTCPReceiveTimeout: return "TCP : Data receive Timeout";
				case S7Consts.errTCPDataReceive: return "TCP : Error receiving Data";
				case S7Consts.errTCPSendTimeout: return "TCP : Data send Timeout";
				case S7Consts.errTCPDataSend: return "TCP : Error sending Data";
				case S7Consts.errTCPConnectionReset: return "TCP : Connection reset by the Peer";
				case S7Consts.errTCPNotConnected: return "CLI : Client not connected";
				case S7Consts.errTCPUnreachableHost: return "TCP : Unreachable host";
				case S7Consts.errIsoConnect: return "ISO : Connection Error";
				case S7Consts.errIsoInvalidPDU: return "ISO : Invalid PDU received";
				case S7Consts.errIsoInvalidDataSize: return "ISO : Invalid Buffer passed to Send/Receive";
				case S7Consts.errCliNegotiatingPDU: return "CLI : Error in PDU negotiation";
				case S7Consts.errCliInvalidParams: return "CLI : invalid param(s) supplied";
				case S7Consts.errCliJobPending: return "CLI : Job pending";
				case S7Consts.errCliTooManyItems: return "CLI : too may items (>20) in multi read/write";
				case S7Consts.errCliInvalidWordLen: return "CLI : invalid WordLength";
				case S7Consts.errCliPartialDataWritten: return "CLI : Partial data written";
				case S7Consts.errCliSizeOverPDU: return "CPU : total data exceeds the PDU size";
				case S7Consts.errCliInvalidPlcAnswer: return "CLI : invalid CPU answer";
				case S7Consts.errCliAddressOutOfRange: return "CPU : Address out of range";
				case S7Consts.errCliInvalidTransportSize: return "CPU : Invalid Transport size";
				case S7Consts.errCliWriteDataSizeMismatch: return "CPU : Data size mismatch";
				case S7Consts.errCliItemNotAvailable: return "CPU : Item not available";
				case S7Consts.errCliInvalidValue: return "CPU : Invalid value supplied";
				case S7Consts.errCliCannotStartPLC: return "CPU : Cannot start PLC";
				case S7Consts.errCliAlreadyRun: return "CPU : PLC already RUN";
				case S7Consts.errCliCannotStopPLC: return "CPU : Cannot stop PLC";
				case S7Consts.errCliCannotCopyRamToRom: return "CPU : Cannot copy RAM to ROM";
				case S7Consts.errCliCannotCompress: return "CPU : Cannot compress";
				case S7Consts.errCliAlreadyStop: return "CPU : PLC already STOP";
				case S7Consts.errCliFunNotAvailable: return "CPU : Function not available";
				case S7Consts.errCliUploadSequenceFailed: return "CPU : Upload sequence failed";
				case S7Consts.errCliInvalidDataSizeRecvd: return "CLI : Invalid data size received";
				case S7Consts.errCliInvalidBlockType: return "CLI : Invalid block type";
				case S7Consts.errCliInvalidBlockNumber: return "CLI : Invalid block number";
				case S7Consts.errCliInvalidBlockSize: return "CLI : Invalid block size";
				case S7Consts.errCliNeedPassword: return "CPU : Function not authorized for current protection level";
				case S7Consts.errCliInvalidPassword: return "CPU : Invalid password";
				case S7Consts.errCliAccessDenied: return "CPU : Access denied";
				case S7Consts.errCliNoPasswordToSetOrClear: return "CPU : No password to set or clear";
				case S7Consts.errCliJobTimeout: return "CLI : Job Timeout";
				case S7Consts.errCliFunctionRefused: return "CLI : function refused by CPU (Unknown error)";
				case S7Consts.errCliPartialDataRead: return "CLI : Partial data read";
				case S7Consts.errCliBufferTooSmall: return "CLI : The buffer supplied is too small to accomplish the operation";
				case S7Consts.errCliDestroying: return "CLI : Cannot perform (destroying)";
				case S7Consts.errCliInvalidParamNumber: return "CLI : Invalid Param Number";
				case S7Consts.errCliCannotChangeParam: return "CLI : Cannot change this param now";
				case S7Consts.errCliFunctionNotImplemented: return "CLI : Function not implemented";
				case S7Consts.errCliFirmwareNotSupported: return "CLI : Firmware not supported";
				case S7Consts.errCliDeviceNotSupported: return "CLI : Device type not supported";
				default: return "CLI : Unknown error (0x" + Convert.ToString(Error, 16) + ")";
			};
		}

		public int LastError()
		{
			return _LastError;
		}

		public int RequestedPduLength()
		{
			return _PduSizeRequested;
		}

		public int NegotiatedPduLength()
		{
			return _PDULength;
		}

		public int ExecTime()
		{
			return Time_ms;
		}

		public int ExecutionTime
		{
			get
			{
				return Time_ms;
			}
		}

		public int PduSizeNegotiated
		{
			get
			{
				return _PDULength;
			}
		}

		public int PduSizeRequested
		{
			get
			{
				return _PduSizeRequested;
			}
			set
			{
				if (value < MinPduSizeToRequest)
					value = MinPduSizeToRequest;
				if (value > MaxPduSizeToRequest)
					value = MaxPduSizeToRequest;
				_PduSizeRequested = value;
			}
		}

		public int PLCPort
		{
			get
			{
				return _PLCPort;
			}
			set
			{
				_PLCPort = value;
			}
		}

		public int ConnTimeout
		{
			get
			{
				return _ConnTimeout;
			}
			set
			{
				_ConnTimeout = value;
			}
		}

		public int RecvTimeout
		{
			get
			{
				return _RecvTimeout;
			}
			set
			{
				_RecvTimeout = value;
			}
		}

		public int SendTimeout
		{
			get
			{
				return _SendTimeout;
			}
			set
			{
				_SendTimeout = value;
			}
		}

		public bool Connected
		{
			get
			{
				return (Socket != null) && (Socket.Connected);
			}
		}
		#endregion
	}
}
