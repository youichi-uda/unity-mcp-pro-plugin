using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using NUnit.Framework;

namespace UnityMcpPro.Tests
{
    /// <summary>The editor must go on when an MCP server does not read what it is sent.</summary>
    [TestFixture]
    public class SlowServerTests
    {
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private const int Size = 4 * 1024 * 1024;
        private readonly CommandRouter _router = new CommandRouter();
        private readonly WebSocketServer _plugin;

        public SlowServerTests() => _plugin = new WebSocketServer(_router);

        private object Connect(out TcpClient server)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var client = new TcpClient();
            client.Connect(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
            server = listener.AcceptTcpClient();
            listener.Stop();

            var type = typeof(WebSocketServer).GetNestedType("Connection", BindingFlags.NonPublic);
            var conn = Activator.CreateInstance(type, true);
            type.GetField("Tcp").SetValue(conn, client);
            type.GetField("Stream").SetValue(conn, client.GetStream());
            type.GetField("Connected").SetValue(conn, true);
            var loop = typeof(WebSocketServer).GetMethod("SendLoop", Any);
            if (loop != null) new Thread(() => loop.Invoke(_plugin, new[] { conn })) { IsBackground = true }.Start();
            return conn;
        }

        /// <summary>Sends on the main thread, as the editor does. Returns the milliseconds that took.</summary>
        private long Send(object conn, TcpClient server, char letter, int size)
        {
            // Without this a send that waits would hang the test run.
            var giveUp = new Timer(_ => server.Close(), null, 5000, Timeout.Infinite);
            var clock = Stopwatch.StartNew();
            typeof(WebSocketServer).GetMethod("SendTextFrame", Any).Invoke(_plugin, new[] { conn, new string(letter, size) });
            clock.Stop();
            giveUp.Dispose();
            return clock.ElapsedMilliseconds;
        }

        private static bool IsConnected(object conn) => (bool)conn.GetType().GetField("Connected").GetValue(conn);

        [Test]
        public void Sending_DoesNotWaitForTheServer_AndKeepsTheOrder()
        {
            var conn = Connect(out var server);
            try
            {
                foreach (char letter in "abc")
                    Assert.Less(Send(conn, server, letter, Size), 1000);

                server.ReceiveTimeout = 5000;
                var reader = new BinaryReader(server.GetStream());
                foreach (char letter in "abc")
                {
                    var head = reader.ReadBytes(14);
                    Assert.AreEqual(0x81, head[0]);
                    Assert.AreEqual(Size, head.Skip(2).Take(8).Aggregate(0L, (n, b) => (n << 8) | b));
                    var text = reader.ReadBytes(Size);
                    Assert.AreEqual(letter, (char)(text[0] ^ head[10]));
                    Assert.AreEqual(letter, (char)(text[Size - 1] ^ head[10 + (Size - 1) % 4]));
                }
                Assert.IsTrue(IsConnected(conn));
            }
            finally { server.Close(); }
        }

        [Test]
        public void TooManyWaitingAnswers_EndOnlyThatConnection()
        {
            var conn = Connect(out var server);
            var other = Connect(out var otherServer);
            try
            {
                for (int i = 0; i < 24 && IsConnected(conn); i++)
                    Assert.Less(Send(conn, server, 'x', Size), 1000);
                Assert.IsFalse(IsConnected(conn));

                Send(other, otherServer, 'y', 10);
                otherServer.ReceiveTimeout = 5000;
                Assert.AreEqual(16, new BinaryReader(otherServer.GetStream()).ReadBytes(16).Length);
                Assert.IsTrue(IsConnected(other));
            }
            finally { server.Close(); otherServer.Close(); }
        }

        private FieldInfo Field(string name) => typeof(WebSocketServer).GetField(name, Any);

        /// <summary>Receives these commands, and goes on when they wait for the main thread.</summary>
        private void Receive(object conn, TcpClient server, params string[] methods)
        {
            Field("_running").SetValue(_plugin, true);
            Field("_connecting").SetValue(_plugin, true); // Update must not look for real servers
            var loop = typeof(WebSocketServer).GetMethod("ReceiveLoop", Any);
            new Thread(() => loop.Invoke(_plugin, new[] { conn })) { IsBackground = true }.Start();
            foreach (string method in methods)
            {
                var text = System.Text.Encoding.UTF8.GetBytes($"{{\"jsonrpc\":\"2.0\",\"id\":\"1\",\"method\":\"{method}\",\"params\":{{}}}}");
                server.GetStream().Write(new byte[] { 0x81, (byte)text.Length }.Concat(text).ToArray(), 0, text.Length + 2);
            }
            var waiting = (System.Collections.ICollection)Field("_mainThreadActions").GetValue(_plugin);
            Assert.IsTrue(SpinWait.SpinUntil(() => waiting.Count >= methods.Length, 5000));
        }

        private void Update() => typeof(WebSocketServer).GetMethod("Update", Any).Invoke(_plugin, null);

        [Test]
        public void CommandsOfAConnectionThatWasCut_DoNotRun()
        {
            int large = 0, deleted = 0;
            _router.Register("large", _ => { large++; return new string('x', Size); });
            _router.Register("delete", _ => ++deleted);
            var conn = Connect(out var server);
            var other = Connect(out var otherServer);
            try
            {
                Receive(conn, server, Enumerable.Repeat("large", 24).Append("delete").ToArray());
                Update();
                Assert.IsFalse(IsConnected(conn));
                Assert.Less(large, 24, "The commands after the cut ran too");
                Assert.AreEqual(0, deleted);

                Receive(other, otherServer, "delete");
                Update();
                Assert.AreEqual(1, deleted, "Another connection has nothing to do with it");
            }
            finally { Field("_running").SetValue(_plugin, false); server.Close(); otherServer.Close(); }
        }

        [Test]
        public void CommandsOfAnOpenConnection_AllRunAndAreAnswered()
        {
            int done = 0;
            _router.Register("work", _ => ++done);
            var conn = Connect(out var server);
            try
            {
                Receive(conn, server, "work", "work", "work");
                Update();
                Assert.AreEqual(3, done);
                server.ReceiveTimeout = 5000;
                var reader = new BinaryReader(server.GetStream());
                for (int i = 0; i < 3; i++)
                {
                    Assert.AreEqual(0x81, reader.ReadByte());
                    Assert.IsNotEmpty(reader.ReadBytes((reader.ReadByte() & 0x7F) + 4));
                }
            }
            finally { Field("_running").SetValue(_plugin, false); server.Close(); }
        }
    }
}
