#region License
/******************************************************************************
 * S7CommPlusDriver
 * 
 * Based on Snap7 (Sharp7.cs) by Davide Nardella licensed under LGPL
 *
 /****************************************************************************/
#endregion

using System;
using System.Net.Sockets;
using System.Threading;

namespace S7CommPlusDriver
{
    // 
    class MsgSocket
	{
		private Socket TCPSocket;
		private int _ReadTimeout = 2000;
		private int _WriteTimeout = 2000;
		private int _ConnectTimeout = 1000;
		public int LastError = 0;

		public MsgSocket()
		{
		}

		~MsgSocket()
		{
			Close();
		}

		public void Close()
		{
			// BA: the receive thread closes after an error while the caller sends or disconnects - only one of them gets the socket
			Interlocked.Exchange(ref TCPSocket, null)?.Dispose();
		}

		private void CreateSocket()
		{
			TCPSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
			TCPSocket.NoDelay = true;
		}

		private void TCPPing(string Host, int Port)
		{
			// To Ping the PLC an Asynchronous socket is used rather then an ICMP packet.
			// This allows the use also across Internet and Firewalls (obviously the port must be opened)           
			LastError = 0;
			Socket PingSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
			try
			{
				IAsyncResult result = PingSocket.BeginConnect(Host, Port, null, null);
				bool success = result.AsyncWaitHandle.WaitOne(_ConnectTimeout, true);

				if (!success)
				{
					LastError = S7Consts.errTCPConnectionFailed;
				}
			}
			catch
			{
				LastError = S7Consts.errTCPConnectionFailed;
			};
			PingSocket.Close();
		}

		public int Connect(string Host, int Port)
		{
			LastError = 0;
			if (!Connected)
			{
				// TWI: TCPPing rausgenommen, stört bei Wireshark Analyse
				//TCPPing(Host, Port);
				if (LastError == 0)
					try
					{
						CreateSocket();
						// BA: upstream used the blocking Connect(); without an answer (device switched off, packets
						// dropped by a firewall) it returned only after the timeout of the operating system.
						IAsyncResult result = TCPSocket.BeginConnect(Host, Port, null, null);
						if (result.AsyncWaitHandle.WaitOne(_ConnectTimeout, true))
							TCPSocket.EndConnect(result);
						else
						{
							Close();
							LastError = S7Consts.errTCPConnectionTimeout;
						}
					}
					catch
					{
						LastError = S7Consts.errTCPConnectionFailed;
					}
			}
			return LastError;
		}

		private int WaitForData(int Size, int Timeout)
		{
			bool Expired = false;
			int SizeAvail;
			int Elapsed = Environment.TickCount;
			int error = 0;   // BA: local, sending and receiving run in two threads
			try
			{
				SizeAvail = TCPSocket.Available;
				while ((SizeAvail < Size) && (!Expired))
				{
					Thread.Sleep(2);
					SizeAvail = TCPSocket.Available;
					Expired = Environment.TickCount - Elapsed > Timeout;
					// If timeout we clean the buffer
					if (Expired && (SizeAvail > 0))
						try
						{
							byte[] Flush = new byte[SizeAvail];
							TCPSocket.Receive(Flush, 0, SizeAvail, SocketFlags.None);
						}
						catch { }
				}
			}
			catch
			{
				error = S7Consts.errTCPDataReceive;
			}
			if (Expired)
			{
				error = S7Consts.errTCPDataReceive;
			}
			return error;
		}

		public int Receive(byte[] Buffer, int Start, int Size)
		{

			int BytesRead = 0;
			int error = WaitForData(Size, _ReadTimeout);
			if (error == 0)
			{
				try
				{
					BytesRead = TCPSocket.Receive(Buffer, Start, Size, SocketFlags.None);
				}
				catch
				{
					error = S7Consts.errTCPDataReceive;
				}
				if (BytesRead == 0) // Connection Reset by the peer
				{
					error = S7Consts.errTCPDataReceive;
					Close();
				}
			}
			return error;
		}

		public int Send(byte[] Buffer, int Size)
		{
			int error = 0;   // BA: local, sending and receiving run in two threads
			try
			{
				int BytesSent = TCPSocket.Send(Buffer, Size, SocketFlags.None);
			}
			catch
			{
				error = S7Consts.errTCPDataSend;
				Close();
			}
			return error;
		}

		public bool Connected
		{
			get
			{
				Socket socket = TCPSocket;   // BA: Close() in the other thread may set it to null in between
				return (socket != null) && socket.Connected;
			}
		}

		public int ReadTimeout
		{
			get
			{
				return _ReadTimeout;
			}
			set
			{
				_ReadTimeout = value;
			}
		}

		public int WriteTimeout
		{
			get
			{
				return _WriteTimeout;
			}
			set
			{
				_WriteTimeout = value;
			}

		}
		public int ConnectTimeout
		{
			get
			{
				return _ConnectTimeout;
			}
			set
			{
				_ConnectTimeout = value;
			}
		}
	}
}
