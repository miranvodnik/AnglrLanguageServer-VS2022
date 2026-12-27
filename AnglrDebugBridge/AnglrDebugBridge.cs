using Anglr.Parser.Core;
using Anglr.Parser.SyntaxTree;
using Anglr.Parser.Walker;
using AnglrBreakPointDBLibrary;
using AnglrDebuggerJsonRpcMessages;
using AnglrLogLibrary;
using Microsoft.VisualStudio.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using StreamJsonRpc;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.SymbolStore;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace AnglrDebuggerBridge
{
    public class AnglrTuple
    {
        public (int lineno, int column) Tuple { get; }
        public AnglrTuple (int lineno, int column) => Tuple = (lineno, column);
        public static explicit operator AnglrTuple ((int lineno, int column) x) => new AnglrTuple (x.lineno, x.column);
        public static bool operator < (AnglrTuple x, AnglrTuple y) => (x.Tuple.lineno < y.Tuple.lineno) || (x.Tuple.lineno == y.Tuple.lineno) && (x.Tuple.column < y.Tuple.column);
        public static bool operator > (AnglrTuple x, AnglrTuple y) => y < x;
        public static bool operator == (AnglrTuple x, AnglrTuple y) => (x.Tuple.lineno == y.Tuple.lineno) && (x.Tuple.column == y.Tuple.column);
        public static bool operator != (AnglrTuple x, AnglrTuple y) => !(x == y);
        public static bool operator <= (AnglrTuple x, AnglrTuple y) => (x.Tuple.lineno < y.Tuple.lineno) || (x.Tuple.lineno == y.Tuple.lineno) && (x.Tuple.column <= y.Tuple.column);
        public static bool operator >= (AnglrTuple x, AnglrTuple y) => y <= x;
        public static AnglrTuple min (AnglrTuple x, AnglrTuple y) => (x < y) ? x : y;
        public static AnglrTuple max (AnglrTuple x, AnglrTuple y) => (x > y) ? x : y;
        public override string ToString () => $"({Tuple.lineno}, {Tuple.column})";
    }
    public class AnglrSelection
    {
        public AnglrTuple SelectionStart { get; }
        public AnglrTuple SelectionEnd { get; }
        public AnglrSelection ((int lineno, int column) start, (int lineno, int column) end)
        {
            SelectionStart = (AnglrTuple) start;
            SelectionEnd = (AnglrTuple) end;
            if (SelectionEnd < SelectionStart)
                throw new InvalidOperationException ($"end position {end} < then start position {start}");
        }
        public AnglrSelection (AnglrTuple x, AnglrTuple y)
        {
            SelectionStart = x;
            SelectionEnd = y;
            if (SelectionEnd < SelectionStart)
                throw new InvalidOperationException ($"end position {y} < then start position {x}");
        }
        public static bool operator < (AnglrSelection x, AnglrSelection y) => x.SelectionEnd <= y.SelectionStart;
        public static bool operator > (AnglrSelection x, AnglrSelection y) => y < x;
        public static bool operator == (AnglrSelection x, AnglrSelection y) => (x.SelectionStart == y.SelectionStart) && (x.SelectionEnd == y.SelectionEnd);
        public static bool operator != (AnglrSelection x, AnglrSelection y) => !(x == y);
        public static bool operator ^ (AnglrSelection x, AnglrSelection y) => !((x < y) || (x > y));    // since AnglrSelection objects are not linearly ordered
                                                                                                        // x^y is not equivalent to x==y. x==y is subset of x^y
        public static AnglrSelection operator * (AnglrSelection x, AnglrSelection y) =>
            (x ^ y) ?
            new AnglrSelection (AnglrTuple.max (x.SelectionStart, y.SelectionStart), AnglrTuple.min (x.SelectionEnd, y.SelectionEnd)) :
            null;
        public static AnglrSelection operator + (AnglrSelection x, AnglrSelection y) =>
            (x ^ y) ?
            new AnglrSelection (AnglrTuple.min (x.SelectionStart, y.SelectionStart), AnglrTuple.max (x.SelectionEnd, y.SelectionEnd)) :
            null;
        public bool IsEmpty () => SelectionStart == SelectionEnd;
        public override string ToString () => $"start: {SelectionStart}, stop: {SelectionEnd}";
    }
    public class AnglrSyntaxTreeHelper
    {
        public (int lineno, int column) FirstSpan { get; private set; }
        public (int lineno, int column) LastSpan { get => _lastSpan; }
        private (int lineno, int column) _lastSpan;
        public AnglrSyntaxTreeHelper () => _lastSpan = (0, 0);

        public string GenerateSourceText (SyntaxTreeBase [] nodes)
        {
            StringBuilder stringBuilder = new StringBuilder ();

            FirstSpan = _lastSpan;
            foreach (var node in nodes)
            {
                node?.Visit
                (
                    (reason, kind, nodeRef, appData) =>
                    {
                        if (!(nodeRef is SyntaxTreeToken))
                            return true;
                        SyntaxTreeToken tokenNode = nodeRef as SyntaxTreeToken;
                        int lineno = tokenNode.lineno;
                        int column = tokenNode.column;
                        if ((AnglrTuple) (lineno, column + tokenNode.text.Length) <= (AnglrTuple) _lastSpan)
                            return true;
                        while (_lastSpan.lineno < lineno)
                        {
                            ++_lastSpan.lineno;
                            _lastSpan.column = 0;
                            stringBuilder.AppendLine ();
                        }
                        while (_lastSpan.column < column)
                        {
                            ++_lastSpan.column;
                            stringBuilder.Append (' ');
                        }
                        _lastSpan.column += tokenNode.text.Length;
                        stringBuilder.Append (tokenNode.text);
                        return true;
                    },
                    stringBuilder
                );
            }

            return stringBuilder.ToString ();
        }

        public AnglrSelection FindSourceSpan (SyntaxTreeBase node)
        {
            bool empty = true;
            (int lineno, int column) sPoint = (0, 0);
            SyntaxTreeToken tokenNode = null;

            node?.Visit
            (
                (reason, kind, nodeRef, appData) =>
                {
                    if (!(nodeRef is SyntaxTreeToken))
                        return true;
                    tokenNode = nodeRef as SyntaxTreeToken;
                    if (empty)
                    {
                        sPoint = (tokenNode.lineno, tokenNode.column);
                        empty = false;
                    }
                    return true;
                },
                null
            );

            if (empty)
                return null;
            return new AnglrSelection (sPoint, (tokenNode.lineno, tokenNode.column + tokenNode.text.Length));
        }
    }
    public class AnglrDebuggerServerBridge : IAnglrServerSideDebugger
    {
        public AnglrLogLevel LogLevel { get; }
        public ParserInterface ParserInterface { get; }
        public NamedPipeClientStream AnglrDebuggerClientStream { get; }
        public JsonRpc Rpc { get; set; }
        public AnglrServerSideDebuggerJsonRpcMessagesHandler AnglrDebugger { get; }
        private AutoResetEvent ParserStepEvent { get; }
        public AnglrBreakPointDBChunk AnglrBreakPointDBChunk { get; }
        public AnglrBitField AnglrProdBitField { get; }
        public AnglrBitField AnglrShiftBitField { get; }
        public AnglrBitField AnglrGotoBitField { get; }
        private object LockingObject { get; }
        private bool DetailedNotifications { get; }
        private bool SingleStepBreakPoint { get; set; }
        private bool BreakBreakPoint { get; set; }
        private bool ConnectBreakPoint { get; set; }
        private SemaphoreSlim Semaphore { get; }
        private int SequenceCount;
        private AnglrSyntaxTreeHelper AnglrSyntaxTreeHelper;
        private StreamWriter outWriter;
        private bool outAll;
#if !ANGLR_DBG_SYNC_RPC
        private int MessageCount { get; }
        private ManualResetEventSlim MessageCountEvent { get; }
        private bool MessageCountFlag { get; }
#endif
        public AnglrDebuggerServerBridge (ParserInterface parserInterface)
        {
            LogLevel = AnglrLogLevel.Info;
            ParserInterface = parserInterface;
            AnglrDebugger = new AnglrServerSideDebuggerJsonRpcMessagesHandler (this);
            Semaphore = new SemaphoreSlim (1);

            ParserStepEvent = new AutoResetEvent (false);

            LockingObject = new object ();
            DetailedNotifications = false;
            SingleStepBreakPoint = false;
            BreakBreakPoint = false;
            ConnectBreakPoint = true;
            AnglrSyntaxTreeHelper = new AnglrSyntaxTreeHelper ();

            AnglrBreakPointDBChunk = new AnglrBreakPointDBChunk ();
            AnglrBreakPointDBChunk.AnglrShiftBPEvent += AnglrBreakPointDBChunk_AnglrShiftBPEvent;
            AnglrBreakPointDBChunk.AnglrGotoBPEvent += AnglrBreakPointDBChunk_AnglrGotoBPEvent;
            AnglrBreakPointDBChunk.AnglrReduceBPEvent += AnglrBreakPointDBChunk_AnglrReduceBPEvent;

            AnglrProdBitField = new AnglrBitField ((uint) ParserInterface.productionLengths ().Length);

            SequenceCount = 0;
#if !ANGLR_DBG_SYNC_RPC
            MessageCount = 0;
            MessageCountFlag = false;
            MessageCountEvent = new ManualResetEventSlim (false);
#endif

            Process process = Process.GetCurrentProcess ();
            AnglrDebuggerClientStream = new NamedPipeClientStream (".", $"anglr-debugger-{process.Id}", PipeDirection.InOut, PipeOptions.Asynchronous);
            Log (AnglrLogLevel.Info, $"<AnglrDebuggerServerBridge>: client pipe 'anglr-debugger-{process.Id}' created");

            ParserInterface.StartParserEvent += ParserInterface_StartParserEvent_Async;
            ParserInterface.SyntaxErrorEvent += ParserInterface_SyntaxErrorEvent_Async;
            ParserInterface.ShiftStepEvent += ParserInterface_ShiftStepEvent_Async;
            ParserInterface.ReduceStepEvent += ParserInterface_ReduceStepEvent_Async;
            ParserInterface.SplitStepEvent += ParserInterface_SplitStepEvent_Async;
            ParserInterface.LoopStepEvent += ParserInterface_LoopStepEvent_Async;
            ParserInterface.JoinEvent += ParserInterface_JoinEvent_Async;
            ParserInterface.FinalStepEvent += ParserInterface_FinalStepEvent_Async;
            ParserInterface.StopParserEvent += ParserInterface_StopParserEvent_Async;

            try
            {
                AnglrDebuggerClientStream.Connect (1000);
                if (AnglrDebuggerClientStream.IsConnected)
                {
                    Log (AnglrLogLevel.Info, $"<AnglrDebuggerServerBridge>: client connected");
                    Rpc = JsonRpc.Attach (AnglrDebuggerClientStream, AnglrDebuggerClientStream, AnglrDebugger);
                    if (Rpc != null)
                    {
                        Log (AnglrLogLevel.Info, $"<AnglrDebuggerServerBridge>: client rpc created");
                        Rpc.Disconnected += Rpc_Disconnected;
                        Log (AnglrLogLevel.Info, $"<AnglrDebuggerServerBridge>: set Disconnected event handler");
                    }
                    else
                        Log (AnglrLogLevel.Info, $"<AnglrDebuggerServerBridge>: client rpc not created");
                }
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private void AnglrBreakPointDBChunk_AnglrShiftBPEvent (AnglrShiftBP bp, bool removed)
        {
        }

        private void AnglrBreakPointDBChunk_AnglrGotoBPEvent (AnglrGotoBP bp, bool removed)
        {
        }

        private void AnglrBreakPointDBChunk_AnglrReduceBPEvent (AnglrReduceBP bp, bool removed)
        {
            Log (AnglrLogLevel.Info, $"change syntax rule break-point: production = {bp.ProductionNumber}, set = {!removed}");
            if (removed)
                AnglrProdBitField.Clear ((uint) bp.ProductionNumber);
            else
                AnglrProdBitField.Set ((uint) bp.ProductionNumber);
        }

        public void Dispose ()
        {
            ParserInterface.StartParserEvent -= ParserInterface_StartParserEvent_Async;
            ParserInterface.SyntaxErrorEvent -= ParserInterface_SyntaxErrorEvent_Async;
            ParserInterface.ShiftStepEvent -= ParserInterface_ShiftStepEvent_Async;
            ParserInterface.ReduceStepEvent -= ParserInterface_ReduceStepEvent_Async;
            ParserInterface.SplitStepEvent -= ParserInterface_SplitStepEvent_Async;
            ParserInterface.LoopStepEvent -= ParserInterface_LoopStepEvent_Async;
            ParserInterface.JoinEvent -= ParserInterface_JoinEvent_Async;
            ParserInterface.FinalStepEvent -= ParserInterface_FinalStepEvent_Async;
            ParserInterface.StopParserEvent -= ParserInterface_StopParserEvent_Async;

            if (Rpc != null)
            {
                Log (AnglrLogLevel.Info, $"<AnglrDebuggerServerBridge>: RPC disposed");
#if !ANGLR_DBG_SYNC_RPC
                int count = 0;
                lock (LockingObject)
                {
                    count = MessageCount;
                    MessageCountFlag = true;
                }
                if (count != 0)
                    MessageCountEvent.Wait ();
#endif
                Rpc.Dispose ();
                Rpc = null;
            }
        }

#if !ANGLR_DBG_SYNC_RPC
        private void IncMessageCount ()
        {
            lock (LockingObject)
            {
                ++MessageCount;
            }
        }

        private void DecMessageCount(int? sequenceNr)
        {
            lock (LockingObject)
            {
                if ((--MessageCount <= 0) && MessageCountFlag)
                    MessageCountEvent.Set ();
                Log (AnglrLogLevel.Info, $"sequence nr = {sequenceNr}");
            }
        }
#endif

        private void Rpc_Disconnected (object sender, JsonRpcDisconnectedEventArgs e)
        {
            ParserStepEvent?.Set ();
            SingleStepBreakPoint = false;
            BreakBreakPoint = false;

            Log (AnglrLogLevel.Info, $"<AnglrDebuggerServerBridge>: RPC disconnected, reason: {e.Reason}");
        }

        public void Log (AnglrLogLevel logLevel, string message)
        {
            if (logLevel < LogLevel)
                return;
            if (Rpc == null)
                return;
            try
            {
                _ = Rpc.NotifyAsync
                (
                    AnglrDebuggerJsonRpcMessageNames.LogMessageName,
                    new AnglrDebuggerLogRequest ()
                    {
                        SequenceNr = ++SequenceCount,
                        LogLevel = (int) logLevel,
                        Message = message
                    }
                );
            }
            catch (Exception ex)
            {
            }
        }

        private void LogException (Exception exception)
        {
            StackTrace stackTrace = new StackTrace ();
            if (stackTrace.FrameCount < 2)
                return;
            StackFrame frame = stackTrace.GetFrame (1);
            MethodBase method = frame.GetMethod ();
            int depth = 0;
            Log (AnglrLogLevel.Error, $"{method.DeclaringType.Name}.{method.Name} exception:");
            while (exception != null)
            {
                Log (AnglrLogLevel.Error, $"\t{depth}: {exception.Message}");
                Log (AnglrLogLevel.Error, $"\t{depth}: {exception.StackTrace}");
                exception = exception.InnerException;
                depth++;
            }
        }

        private bool CheckBreakPoint ()
        {
            bool connect = ConnectBreakPoint;
            bool check = false;
            lock (LockingObject)
            {
                check = SingleStepBreakPoint || BreakBreakPoint || ConnectBreakPoint;
                SingleStepBreakPoint = BreakBreakPoint = ConnectBreakPoint = false;
            }
            if (check)
            {
                Log (AnglrLogLevel.Debug, $"parser step event: notify");
                if (true)
                {
                    _ = Rpc.NotifyAsync
                    (
                        AnglrDebuggerJsonRpcMessageNames.DbgBreakPointHitMessageName,
                        new AnglrDebuggerDbgBreakPointHitRequest ()
                        {
                            SequenceNr = ++SequenceCount,
                            Connect = connect
                        }
                    );
                }
                Log (AnglrLogLevel.Debug, $"parser step event: wait");
                ParserStepEvent.WaitOne ();
                Log (AnglrLogLevel.Debug, $"parser step event: continue");
            }
            return check;
        }

        //
        // The ANGLR_DBG_SYNC_RPC switch is intended for handling RPC messages.
        //
        // When enabled, all RPC messages are exchanged synchronously. This
        // means that the next message is sent only after a response to the
        // previous one has been received. This method is easier, especially
        // if the answers are connected to each other. However, it is slower.
        //
        // When disabled, all RPC messages are exchanged asynchronously. This
        // means that the next message is sent only after a response to the
        // previous one has been received. This means that messages are sent
        // regardless of when (or if at all) responses are received. This
        // method is faster and particularly suitable when the responses are
        // not interrelated. However, if they are interrelated, problems may
        // arise because the order of responses is not necessarily the same
        // as the order of messages. In this case, it is necessary to
        // implement additional logic that can resolve the order of responses.
        // With this method, it is necessary to be careful about releasing the
        // RPC channel. Before releasing it, it is necessary to wait for all
        // delayed responses to arrive. See the Dispose() method.
        //

#if ANGLR_DBG_SYNC_RPC

        //
        // The methods in this block are executed synchronously
        // with respect to the JsonRpc object through which
        // RPC messages are exchanged.
        //

        private void ParserInterface_StartParserEvent_Async (int stackNr, object [] info = null)
        {
            if (!AnglrDebuggerClientStream.IsConnected)
                return;

            if (info != null)
            {
                bool outind = false;
                foreach (object obj in info)
                {
                    if ((obj == null) || !(obj is string))
                        continue;
                    if ((string) obj == "out")
                    {
                        outind = true;
                        continue;
                    }
                    if (outind)
                    {
                        Log (AnglrLogLevel.Info, $"<AnglrDebuggerServerBridge>: trace file name = '{(string) obj}'");
                        outind = false;
                        try
                        {
                            outWriter = File.CreateText ((string) obj);
                            outWriter.AutoFlush = true;
                            outAll = true;
                        }
                        catch (Exception)
                        {
                            outWriter = null;
                        }
                    }
                }
            }

            try
            {
                outWriter?.WriteLine ($"start parser");

                Log (AnglrLogLevel.Info, $"<AnglrDebuggerServerBridge>: client connection request task created");
                AnglrDebuggerConnectResponse anglrDebuggerConnectResponse = Rpc.InvokeAsync<AnglrDebuggerConnectResponse>
                (
                    AnglrDebuggerJsonRpcMessageNames.ConnectMessageName,
                    new AnglrDebuggerConnectRequest ()
                    {
                        SequenceNr = ++SequenceCount,
                        StackNr = stackNr,
                        MagicNumber = ParserInterface.magicNumber (),
                        Info = info
                    }
                ).Result;

                Log (AnglrLogLevel.Info, $"<AnglrDebuggerServerBridge>: client connection response received");
                if (anglrDebuggerConnectResponse == null)
                {
                    Log (AnglrLogLevel.Warn, $"<AnglrDebuggerServerBridge>: client connection response invalid, dispose client side pipe");
                    AnglrDebuggerClientStream.Dispose ();
                    return;
                }
                if (!anglrDebuggerConnectResponse.Valid)
                {
                    Log (AnglrLogLevel.Warn, $"<AnglrDebuggerServerBridge>: debugged process was rejected by debugger process because");
                    Log (AnglrLogLevel.Warn, $"                             magic numbers between source anglr file");
                    Log (AnglrLogLevel.Warn, $"                             and the one used to create this process do not agree.");
                    Log (AnglrLogLevel.Warn, $"                             Files should be literally equal not only functionally.");
                    Log (AnglrLogLevel.Warn, $"                             Try to recompile this process using anglr file used by debugger");
                    AnglrDebuggerClientStream.Dispose ();
                    return;
                }
                if (anglrDebuggerConnectResponse.BreakPointDB != null)
                {
                    Log (AnglrLogLevel.Info, $"BreakPointDB = {anglrDebuggerConnectResponse.BreakPointDB}");
                    AnglrBreakPointDBChunk?.ApplyChanges (JsonConvert.DeserializeObject<AnglrBreakPointDBChunk> (anglrDebuggerConnectResponse.BreakPointDB));
                }
                CheckBreakPoint ();
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private void ParserInterface_SyntaxErrorEvent_Async (int stackNr, int state)
        {
            if (outAll)
                outWriter?.WriteLine ($"syntax error: {stackNr}, {state}");
            if (!AnglrDebuggerClientStream.IsConnected)
                return;

            try
            {
                if (DetailedNotifications)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client syntax error request task created");
                    _ = Rpc.NotifyAsync
                    (
                        AnglrDebuggerJsonRpcMessageNames.SyntaxErrorMessageName,
                        new AnglrDebuggerSyntaxErrorRequest ()
                        {
                            SequenceNr = ++SequenceCount,
                            StackNr = stackNr,
                            State = state
                        }
                    );
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client syntax error response received");
                }
                CheckBreakPoint ();
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private void ParserInterface_ShiftStepEvent_Async (int stackNr, int state, int tokenValue, string tokenName, string tokenText, bool conflict)
        {
            if (outAll)
                outWriter?.WriteLine ($"shift: {stackNr}, {state}, {tokenValue}, {tokenName}, {tokenText}");
            if (!AnglrDebuggerClientStream.IsConnected)
                return;

            try
            {
                if (DetailedNotifications)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client shift step request task created");
                    _ = Rpc.NotifyAsync
                    (
                        AnglrDebuggerJsonRpcMessageNames.ShiftStepMessageName,
                        new AnglrDebuggerShiftStepRequest ()
                        {
                            SequenceNr = ++SequenceCount,
                            StackNr = stackNr,
                            State = state,
                            TokenValue = tokenValue,
                            TokenName = tokenName,
                            TokenText = tokenText,
                            Conflict = conflict
                        }
                    );
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client shift step response received");
                }
                CheckBreakPoint ();
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private void ParserInterface_ReduceStepEvent_Async (int stackNr, int prodNr, int ruleNr, string ruleName, int prodLen, int fallingState, int bottomState, int risingState, Anglr.Parser.SyntaxTree.SyntaxTreeBase currentValue, bool conflict)
        {
            if (outAll)
                outWriter?.WriteLine ($"reduce: {stackNr}, {prodNr}, {ruleNr}, {ruleName}, {prodLen}, {fallingState}, {bottomState}, {risingState}");
            if (!AnglrDebuggerClientStream.IsConnected)
                return;

            try
            {
                if (DetailedNotifications)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client reduce step request task created");
                    _ = Rpc.NotifyAsync
                    (
                        AnglrDebuggerJsonRpcMessageNames.ReduceStepMessageName,
                        new AnglrDebuggerReduceStepRequest ()
                        {
                            SequenceNr = ++SequenceCount,
                            StackNr = stackNr,
                            ProdNr = prodNr,
                            RuleNr = ruleNr,
                            RuleName = ruleName,
                            ProdLen = prodLen,
                            FallingState = fallingState,
                            BottomState = bottomState,
                            RisingState = risingState,
                            Conflict = conflict
                        }
                    );
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client reduce step response received");
                }
            }
            catch (Exception e)
            {
                LogException (e);
            }
            if (AnglrProdBitField.Check ((uint) prodNr) == 0)
                return;
            Log
            (
                AnglrLogLevel.Info,
                $"syntax rule break-point {stackNr}\n" +
                $"\tsyntax rule name:  {ruleName}\n" +
                $"\tproduction number: {prodNr}\n" +
                $"\tsyntax rule nr.:   {ruleNr}\n" +
                $"\tstate transitions: {fallingState} --> {bottomState} --> {risingState}"
            );
            BreakBreakPoint = true;
            CheckBreakPoint ();
        }

        private void ParserInterface_SplitStepEvent_Async (int oldStackNr, int newStackNr, bool begin)
        {
            if (outAll)
                outWriter?.WriteLine ($"split: {oldStackNr}, {newStackNr}");
            if (!AnglrDebuggerClientStream.IsConnected)
                return;

            try
            {
                if (DetailedNotifications)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client split step request task created");
                    _ = Rpc.NotifyAsync
                    (
                        AnglrDebuggerJsonRpcMessageNames.SplitStepMessageName,
                        new AnglrDebuggerSplitStepRequest ()
                        {
                            SequenceNr = ++SequenceCount,
                            OldStackNr = oldStackNr,
                            NewStackNr = newStackNr,
                            Begin = begin
                        }
                    );
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client split step response received");
                }
                CheckBreakPoint ();
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private void ParserInterface_LoopStepEvent_Async (int stackNr, int state)
        {
            if (outAll)
                outWriter?.WriteLine ($"loop: {stackNr}, {state}");
            if (!AnglrDebuggerClientStream.IsConnected)
                return;

            try
            {
                if (DetailedNotifications)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client loop step request task created");
                    _ = Rpc.NotifyAsync
                    (
                        AnglrDebuggerJsonRpcMessageNames.LoopStepMessageName,
                        new AnglrDebuggerLoopStepRequest ()
                        {
                            SequenceNr = ++SequenceCount,
                            StackNr = stackNr,
                            State = state
                        }
                    );
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client loop step response received");
                }
                CheckBreakPoint ();
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private void ParserInterface_JoinEvent_Async (int stackNr, int joinNr)
        {
            if (outAll)
                outWriter?.WriteLine ($"join: {stackNr}, {joinNr}");
            if (!AnglrDebuggerClientStream.IsConnected)
                return;

            try
            {
                if (DetailedNotifications)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client join request task created");
                    _ = Rpc.NotifyAsync
                    (
                        AnglrDebuggerJsonRpcMessageNames.JoinMessageName,
                        new AnglrDebuggerJoinRequest ()
                        {
                            SequenceNr = ++SequenceCount,
                            StackNr = stackNr,
                            JoinNr = joinNr
                        }
                    );
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client join response received");
                }
                CheckBreakPoint ();
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private void ParserInterface_FinalStepEvent_Async (int stackNr)
        {
            outWriter?.WriteLine ($"final: {stackNr}");
            if (!AnglrDebuggerClientStream.IsConnected)
                return;

            try
            {
                if (DetailedNotifications)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client final step request task created");
                    _ = Rpc.NotifyAsync
                    (
                        AnglrDebuggerJsonRpcMessageNames.FinalStepMessageName,
                        new AnglrDebuggerFinalStepRequest ()
                        {
                            SequenceNr = ++SequenceCount,
                            StackNr = stackNr
                        }
                    );
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client final step response received");
                }
                CheckBreakPoint ();
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private void ParserInterface_StopParserEvent_Async ()
        {
            outWriter?.WriteLine ($"stop parser");
            outWriter?.Close ();
            outWriter = null;
            if (!AnglrDebuggerClientStream.IsConnected)
                return;

            try
            {
                if (DetailedNotifications)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client stop parser request task created");
                    _ = Rpc.NotifyAsync
                    (
                        AnglrDebuggerJsonRpcMessageNames.StopParserMessageName,
                        new AnglrDebuggerStopParserRequest ()
                        {
                            SequenceNr = ++SequenceCount
                        }
                    );
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerServerBridge>: client stop parser response received");
                }
                BreakBreakPoint = true;
                CheckBreakPoint ();
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }
#else

        //
        // The methods in this block are executed asynchronously
        // with respect to the JsonRpc object through which
        // RPC messages are exchanged. Every method is in fact
        // asynchronous task invoking message exchange. The methods
        // in both blocks are similar. The key difference in this
        // block is that it is necessary to count RPC messages.
        //

        private async void ParserInterface_StartParserEvent_Async (int stackNr)
        {
            try
            {
                ParserStepEvent.WaitOne ();

                if (AnglrDebuggerClientStream.IsConnected)
                {
                    Log (AnglrLogLevel.Info, $"<AnglrDebuggerClientBridge>: client connection request task created");
                    IncMessageCount ();
                    AnglrDebuggerConnectResponse anglrDebuggerConnectResponse = await Rpc.InvokeAsync<AnglrDebuggerConnectResponse>
                    (
                        AnglrDebuggerJsonRpcMessageNames.ConnectMessageName,
                        new AnglrDebuggerConnectRequest ()
                        {
                            SequenceNr = Interlocked.Increment(ref SequenceCount),
                            StackNr = stackNr,
                            MagicNumber = ParserInterface.magicNumber ()
                        }
                    );
                    DecMessageCount (anglrDebuggerConnectResponse?.SequenceNr);
                    if (anglrDebuggerConnectResponse.Valid)
                        return;
                    AnglrDebuggerClientStream.Dispose ();
                }
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private async void ParserInterface_SyntaxErrorEvent_Async (int stackNr, int state)
        {
            try
            {
                if (CheckBreakPoint ())
                    ParserStepEvent.WaitOne ();

                if (AnglrDebuggerClientStream.IsConnected)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client syntax error request task created");
                    IncMessageCount ();
                    AnglrDebuggerSyntaxErrorResponse anglrDebuggerSyntaxErrorResponse = await Rpc.InvokeAsync<AnglrDebuggerSyntaxErrorResponse>
                    (
                        AnglrDebuggerJsonRpcMessageNames.SyntaxErrorMessageName,
                        new AnglrDebuggerSyntaxErrorRequest ()
                        {
                            SequenceNr = Interlocked.Increment (ref SequenceCount),
                            StackNr = stackNr,
                            State = state
                        }
                    );
                    DecMessageCount (anglrDebuggerSyntaxErrorResponse?.SequenceNr);
                    if (anglrDebuggerSyntaxErrorResponse == null)
                        return;
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client syntax error response received");
                }
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private async void ParserInterface_ShiftStepEvent_Async (int stackNr, int state, int tokenValue, string tokenText, bool conflict)
        {
            try
            {
                if (CheckBreakPoint ())
                    ParserStepEvent.WaitOne ();

                if (AnglrDebuggerClientStream.IsConnected)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client shift step request task created");
                    IncMessageCount ();
                    AnglrDebuggerShiftStepResponse anglrDebuggerShiftStepResponse = await Rpc.InvokeAsync<AnglrDebuggerShiftStepResponse>
                    (
                        AnglrDebuggerJsonRpcMessageNames.ShiftStepMessageName,
                        new AnglrDebuggerShiftStepRequest ()
                        {
                            SequenceNr = Interlocked.Increment (ref SequenceCount),
                            StackNr = stackNr,
                            State = state,
                            TokenValue = tokenValue,
                            TokenText = tokenText,
                            Conflict = conflict
                        }
                    );
                    DecMessageCount (anglrDebuggerShiftStepResponse?.SequenceNr);
                    if (anglrDebuggerShiftStepResponse == null)
                        return;
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client shift step response received");
                }
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private async void ParserInterface_ReduceStepEvent_Async (int stackNr, int prodNr, int ruleNr, int prodLen, int fallingState, int bottomState, int risingState, Anglr.Parser.SyntaxTree.SyntaxTreeBase currentValue, bool conflict)
        {
            try
            {
                if (CheckBreakPoint ())
                    ParserStepEvent.WaitOne ();

                if (AnglrDebuggerClientStream.IsConnected)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client reduce step request task created");
                    IncMessageCount ();
                    AnglrDebuggerReduceStepResponse anglrDebuggerReduceStepResponse = await Rpc.InvokeAsync<AnglrDebuggerReduceStepResponse>
                    (
                        AnglrDebuggerJsonRpcMessageNames.ReduceStepMessageName,
                        new AnglrDebuggerReduceStepRequest ()
                        {
                            SequenceNr = Interlocked.Increment (ref SequenceCount),
                            StackNr = stackNr,
                            ProdNr = prodNr,
                            RuleNr = ruleNr,
                            ProdLen = prodLen,
                            FallingState = fallingState,
                            BottomState = bottomState,
                            RisingState = risingState,
                            Conflict = conflict
                        }
                    );
                    DecMessageCount (anglrDebuggerReduceStepResponse?.SequenceNr);
                    if (anglrDebuggerReduceStepResponse == null)
                        return;
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client reduce step response received");
                }
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private async void ParserInterface_SplitStepEvent_Async (int stackNr, int state, bool begin)
        {
            try
            {
                if (CheckBreakPoint ())
                    ParserStepEvent.WaitOne ();

                if (AnglrDebuggerClientStream.IsConnected)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client split step request task created");
                    IncMessageCount ();
                    AnglrDebuggerSplitStepResponse anglrDebuggerSplitStepResponse = await Rpc.InvokeAsync<AnglrDebuggerSplitStepResponse>
                    (
                        AnglrDebuggerJsonRpcMessageNames.SplitStepMessageName,
                        new AnglrDebuggerSplitStepRequest ()
                        {
                            SequenceNr = Interlocked.Increment (ref SequenceCount),
                            StackNr = stackNr,
                            State = state,
                            Begin = begin
                        }
                    );
                    DecMessageCount (anglrDebuggerSplitStepResponse?.SequenceNr);
                    if (anglrDebuggerSplitStepResponse == null)
                        return;
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client split step response received");
                }
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private async void ParserInterface_LoopStepEvent_Async (int stackNr, int state)
        {
            try
            {
                if (CheckBreakPoint ())
                    ParserStepEvent.WaitOne ();

                if (AnglrDebuggerClientStream.IsConnected)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client loop step request task created");
                    IncMessageCount ();
                    AnglrDebuggerLoopStepResponse anglrDebuggerLoopStepResponse = await Rpc.InvokeAsync<AnglrDebuggerLoopStepResponse>
                    (
                        AnglrDebuggerJsonRpcMessageNames.LoopStepMessageName,
                        new AnglrDebuggerLoopStepRequest ()
                        {
                            SequenceNr = Interlocked.Increment (ref SequenceCount),
                            StackNr = stackNr,
                            State = state
                        }
                    );
                    DecMessageCount (anglrDebuggerLoopStepResponse?.SequenceNr);
                    if (anglrDebuggerLoopStepResponse == null)
                        return;
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client loop step response received");
                }
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private async void ParserInterface_JoinEvent_Async (int stackNr, int joinNr)
        {
            try
            {
                if (CheckBreakPoint ())
                    ParserStepEvent.WaitOne ();

                if (AnglrDebuggerClientStream.IsConnected)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client join request task created");
                    IncMessageCount ();
                    AnglrDebuggerJoinResponse anglrDebuggerJoinResponse = await Rpc.InvokeAsync<AnglrDebuggerJoinResponse>
                    (
                        AnglrDebuggerJsonRpcMessageNames.JoinMessageName,
                        new AnglrDebuggerJoinRequest ()
                        {
                            SequenceNr = Interlocked.Increment (ref SequenceCount),
                            StackNr = stackNr,
                            JoinNr = joinNr
                        }
                    );
                    DecMessageCount (anglrDebuggerJoinResponse?.SequenceNr);
                    if (anglrDebuggerJoinResponse == null)
                        return;
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client join response received");
                }
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private async void ParserInterface_FinalStepEvent_Async (int stackNr)
        {
            try
            {
                if (CheckBreakPoint ())
                    ParserStepEvent.WaitOne ();

                if (AnglrDebuggerClientStream.IsConnected)
                {
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client final step request task created");
                    IncMessageCount ();
                    AnglrDebuggerFinalStepResponse anglrDebuggerFinalStepResponse = await Rpc.InvokeAsync<AnglrDebuggerFinalStepResponse>
                    (
                        AnglrDebuggerJsonRpcMessageNames.FinalStepMessageName,
                        new AnglrDebuggerFinalStepRequest ()
                        {
                            SequenceNr = Interlocked.Increment (ref SequenceCount),
                            StackNr = stackNr
                        }
                    );
                    DecMessageCount (anglrDebuggerFinalStepResponse?.SequenceNr);
                    if (anglrDebuggerFinalStepResponse == null)
                        return;
                    Log (AnglrLogLevel.Trace, $"<AnglrDebuggerClientBridge>: client final step response received");
                }
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }

        private async void ParserInterface_StopParserEvent_Async ()
        {
            try
            {
                if (CheckBreakPoint ())
                    ParserStepEvent.WaitOne ();

                if (AnglrDebuggerClientStream.IsConnected)
                {
                    Log (AnglrLogLevel.Info, $"<AnglrDebuggerClientBridge>: client stop parser request task created");
                    IncMessageCount ();
                    AnglrDebuggerStopParserResponse anglrDebuggerStopParserResponse = await Rpc.InvokeAsync<AnglrDebuggerStopParserResponse>
                    (
                        AnglrDebuggerJsonRpcMessageNames.StopParserMessageName,
                        new AnglrDebuggerStopParserRequest ()
                        {
                            SequenceNr = Interlocked.Increment (ref SequenceCount)
                        }
                    );
                    DecMessageCount (anglrDebuggerStopParserResponse?.SequenceNr);
                    if (anglrDebuggerStopParserResponse == null)
                        return;
                    Log (AnglrLogLevel.Info, $"<AnglrDebuggerClientBridge>: client stop parser response received");
                }
            }
            catch (Exception e)
            {
                LogException (e);
            }
        }
#endif

        public void DbgSingleStepMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerDbgSingleStepRequest dbgSingleStepMessageRequest = e as AnglrDebuggerDbgSingleStepRequest;
            lock (LockingObject)
            {
                try
                {
                    if (dbgSingleStepMessageRequest.BreakPointDB != null)
                    {
                        Log (AnglrLogLevel.Info, $"BreakPointDB = {dbgSingleStepMessageRequest.BreakPointDB}");
                        AnglrBreakPointDBChunk?.ApplyChanges (JsonConvert.DeserializeObject<AnglrBreakPointDBChunk> (dbgSingleStepMessageRequest.BreakPointDB));
                    }
                    SingleStepBreakPoint = true;
                    ParserStepEvent.Set ();
                }
                catch (Exception ex)
                {
                    LogException (ex);
                }
            }
        }

        public void DbgBreakMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerDbgBreakRequest dbgBreakMessageRequest = e as AnglrDebuggerDbgBreakRequest;
            lock (LockingObject)
            {
                BreakBreakPoint = true;
                ParserStepEvent.Reset ();
            }
        }

        public void DbgContinueMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerDbgContinueRequest dbgContinueMessageRequest = e as AnglrDebuggerDbgContinueRequest;
            lock (LockingObject)
            {
                try
                {
                    if (dbgContinueMessageRequest.BreakPointDB != null)
                    {
                        Log (AnglrLogLevel.Info, $"BreakPointDB = {dbgContinueMessageRequest.BreakPointDB}");
                        AnglrBreakPointDBChunk?.ApplyChanges (JsonConvert.DeserializeObject<AnglrBreakPointDBChunk> (dbgContinueMessageRequest.BreakPointDB));
                    }
                    ParserStepEvent.Set ();
                }
                catch (Exception ex)
                {
                    LogException (ex);
                }
            }
        }

        public void DbgAddBreakPointMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerDbgAddBreakPointRequest dbgAddBreakPointMessageRequest = e as AnglrDebuggerDbgAddBreakPointRequest;
            lock (LockingObject)
            {
            }
        }

        public void DbgDeleteBreakPointMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerDbgDeleteBreakPointRequest dbgDeleteBreakPointMessageRequest = e as AnglrDebuggerDbgDeleteBreakPointRequest;
            lock (LockingObject)
            {
            }
        }

        public AnglrDebuggerGetPDASnapshotResponse GetPDASnapshotMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerGetPDASnapshotRequest getPDASnapshotRequest = e as AnglrDebuggerGetPDASnapshotRequest;
            if (getPDASnapshotRequest == null)
            {
                Log (AnglrLogLevel.Info, $"empty PDA snapshot request");
                return null;
            }

            Log (AnglrLogLevel.Info, $"PDA snapshot request nr. {getPDASnapshotRequest.SequenceNr}");
            try
            {
                int step = 0;
                Semaphore.Wait ();
                AnglrDebuggerGetPDASnapshotResponse getPDASnapshotResponse = new AnglrDebuggerGetPDASnapshotResponse ()
                {
                    SequenceNr = getPDASnapshotRequest.SequenceNr,
                    PDAStackSet = new AnglrDebuggerGetPDAStack [ParserInterface.parserStacks.Count],
                    DeltaSourceText = null
                };
                AnglrDebuggerGetPDAStack [] PDAStackSet = getPDASnapshotResponse.PDAStackSet;
                int stackCounter = 0;
                foreach (var stack in ParserInterface.parserStacks)
                {
                    int [] stateStack = stack.stateStack.ToArray ();
                    SyntaxTreeBase [] valueStack = stack.valueStack.ToArray ();
                    int depth = stack.stateStack.stackDepth;
                    AnglrDebuggerGetPDAStackCell [] PdaStackCells = new AnglrDebuggerGetPDAStackCell [depth];
                    (int lineno, int column) startSpan = (0, 0);
                    (int lineno, int column) endSpan = (0, 0);

                    if (stackCounter == 0)
                    {
                        getPDASnapshotResponse.DeltaSourceText = AnglrSyntaxTreeHelper.GenerateSourceText (valueStack);
                        getPDASnapshotResponse.StartSpan = AnglrSyntaxTreeHelper.FirstSpan;
                        getPDASnapshotResponse.EndSpan = AnglrSyntaxTreeHelper.LastSpan;
                    }

                    for (int i = 0; i < depth; i++)
                    {
                        SyntaxTreeBase symbol = valueStack [i];
                        if (symbol == null)
                        {
                            AnglrDebuggerGetPDAStackCell cell = new AnglrDebuggerGetPDAStackCell ()
                            {
                                IsTerminal = false,
                                Code = 0,
                                Name = "null",
                                Value = "null",
                                State = stateStack [i],
                                StartSpan = startSpan,
                                EndSpan = endSpan
                            };
                            PdaStackCells [i] = cell;
                        }
                        else
                        {
                            AnglrSelection nodeSpan = AnglrSyntaxTreeHelper.FindSourceSpan (symbol);
                            if (!ReferenceEquals (nodeSpan, null))
                            {
                                startSpan = nodeSpan.SelectionStart.Tuple;
                                endSpan = nodeSpan.SelectionEnd.Tuple;
                            }
                            if (symbol is SyntaxTreeToken)
                            {
                                SyntaxTreeToken token = (SyntaxTreeToken) symbol;
                                string name = "none";
                                if (token.token < ParserInterface.minNonTerminalCode ())
                                {
                                    if (token.token >= ParserInterface.minTerminalCode ())
                                        name = ParserInterface.terminalNames () [token.token - ParserInterface.minTerminalCode ()];
                                }
                                else
                                    name = ParserInterface.nonTerminalNames () [token.token - ParserInterface.minNonTerminalCode ()];
                                AnglrDebuggerGetPDAStackCell cell = new AnglrDebuggerGetPDAStackCell ()
                                {
                                    IsTerminal = token.token < ParserInterface.minNonTerminalCode (),
                                    Code = (int) token.token,
                                    Name = name,
                                    Value = token.text,
                                    State = stateStack [i],
                                    StartSpan = startSpan,
                                    EndSpan = endSpan
                                };
                                PdaStackCells [i] = cell;
                            }
                            else
                            {
                                string name = "none";
                                if (symbol.id < ParserInterface.minNonTerminalCode ())
                                {
                                    if (symbol.id >= ParserInterface.minTerminalCode ())
                                        name = ParserInterface.terminalNames () [symbol.id - ParserInterface.minTerminalCode ()];
                                }
                                else
                                    name = ParserInterface.nonTerminalNames () [symbol.id - ParserInterface.minNonTerminalCode ()];
                                AnglrDebuggerGetPDAStackCell cell = new AnglrDebuggerGetPDAStackCell ()
                                {
                                    IsTerminal = symbol.id < ParserInterface.minNonTerminalCode (),
                                    Code = (int) symbol.id,
                                    Name = name,
                                    Value = "",
                                    State = stateStack [i],
                                    StartSpan = startSpan,
                                    EndSpan = endSpan
                                };
                                PdaStackCells [i] = cell;
                            }
                            startSpan = endSpan;
                        }
                    }
                    PDAStackSet [stackCounter++] = new AnglrDebuggerGetPDAStack ()
                    {
                        PDAStackId = stack.stackCounter,
                        PDAStackCells = PdaStackCells
                    };
                }
                return getPDASnapshotResponse;
            }
            catch (Exception ex)
            {
                Log (AnglrLogLevel.Error, ex.ToString ());
                return null;
            }
            finally
            {
                Semaphore.Release ();
            }
        }
    }

    /// <summary>
    /// This class implements the infrastructure needed for sequential or
    /// parallel execution of parser debugging tasks initiated by external
    /// process using JsonRpc communication.
    /// </summary>
    public class AnglrDebuggerClientBridge
    {
        [Obfuscation (Exclude = true)]
        public AnglrLogLevel LogLevel { get; set; }

        [Obfuscation (Exclude = true)]
        public string FileName { get; set; }
        [Obfuscation (Exclude = true)]
        public string Arguments { get; set; }
        [Obfuscation (Exclude = true)]
        public string WorkingDirectory { get; set; }
        [Obfuscation (Exclude = true)]
        public string OutFileName { get; set; }
        [Obfuscation (Exclude = true)]
        public string ErrFileName { get; set; }
        [Obfuscation (Exclude = true)]
        public bool IsRunning { get; set; }

        private Process process;

        /// <summary>
        /// default constructor used by save/restore methods
        /// </summary>
        public AnglrDebuggerClientBridge ()
        {
            LogLevel = AnglrLogLevel.Info;
            FileName = "";
            Arguments = "";
            WorkingDirectory = "";
            OutFileName = "";
            ErrFileName = "";
            IsRunning = false;
            process = null;
        }

        /// <summary>
        /// constructor used by debugger activation
        /// </summary>
        /// <param name="fileName">
        /// executable file path
        /// </param>
        /// <param name="arguments">
        /// string containing executable file arguments
        /// </param>
        /// <param name="workingDirectory">
        /// working directory of executable file
        /// </param>
        /// <param name="outFileName">
        /// output file path
        /// </param>
        /// <param name="errFileName">
        /// error file path
        /// </param>
        public AnglrDebuggerClientBridge (string fileName, string arguments, string workingDirectory, string outFileName = null, string errFileName = null)
        {
            LogLevel = AnglrLogLevel.Trace;
            FileName = fileName;
            Arguments = arguments;
            WorkingDirectory = workingDirectory;
            OutFileName = outFileName;
            ErrFileName = errFileName;
            IsRunning = false;
            process = null;
        }

        /// <summary>
        /// This method stop debugged process by killing it. It is used at the end of
        /// application to store basic debugging info into persisting storage of
        /// user's AppData: C:\Users\$(user-name)\AppData\Local\.anglr
        /// </summary>
        public void Reset ()
        {
            process?.Kill ();
            IsRunning = false;
        }

        /// <summary>
        /// Display exception message using user interface's Log functionality
        /// </summary>
        /// <param name="userInterface">
        /// reference to user interface object
        /// </param>
        /// <param name="exception">
        /// reference to reported exception
        /// </param>
        private void LogException (IAnglrClientSideDebuggerInvoker userInterface, Exception exception)
        {
            StackTrace stackTrace = new StackTrace ();
            if (stackTrace.FrameCount < 2)
                return;
            StackFrame frame = stackTrace.GetFrame (1);
            MethodBase method = frame.GetMethod ();
            int depth = 0;
            userInterface?.Logger?.ErrorLine ($"{method.DeclaringType.Name}.{method.Name} exception:");
            while (exception != null)
            {
                userInterface?.Logger?.ErrorLine ($"\t{depth}: {exception.Message}");
                userInterface?.Logger?.ErrorLine ($"\t{depth}: {exception.StackTrace}");
                exception = exception.InnerException;
                depth++;
            }
        }

        /// <summary>
        /// This method represents task which does the following things:
        /// <list type="bullet">
        /// <item>
        /// <term>
        /// create process which will be debugged
        /// </term>
        /// <description>
        /// it initializes ProcessStartInfo object with executable file name,
        /// arguments used by this executable
        /// and initial working directory
        /// </description>
        /// </item>
        /// <item>
        /// <term>
        /// start process
        /// </term>
        /// <description>
        /// using ProcessStartInfo object, created in the previous step,
        /// it starts process by using object's Start() method
        /// </description>
        /// </item>
        /// <item>
        /// <term>
        /// start process controlling task
        /// </term>
        /// <description>
        /// then it is started special task, which establishes communication
        /// link with process being debugged, in fact with every instance of
        /// Anglr parser object created by debugged process. Debugged process
        /// should be built in such way that this is possible, otherwise the
        /// debugged process will run unnoticed.
        /// </description>
        /// </item>
        /// <item>
        /// <term>
        /// dispose terminated project
        /// </term>
        /// <description>
        /// when debugged process stop running, this task cleans all its resources
        /// and terminates its job.
        /// </description>
        /// </item>
        /// </list>
        /// </summary>
        /// <param name="userInterface">
        /// reference to user interface object, which implements interface
        /// IAnglrServerSideDebuggerInvoker
        /// </param>
        /// <returns></returns>
        public async Task DebuggedProcessCtrlAsync (IAnglrClientSideDebuggerInvoker userInterface)
        {
            using (process = new Process ())
            {
                ProcessStartInfo info = new ProcessStartInfo ();
                info.FileName = FileName;
                info.Arguments = Arguments;
                info.WorkingDirectory = WorkingDirectory;
                info.RedirectStandardOutput = (OutFileName != null);
                info.RedirectStandardError = (ErrFileName != null);
                info.UseShellExecute = false;
                info.CreateNoWindow = true;

                process.StartInfo = info;

                if (process.Start ())
                {
                    // prepare cancellation token
                    CancellationTokenSource cancellationToken = new CancellationTokenSource ();

                    // prepare redirection sources for standard output and standard error
                    Task outTask = (OutFileName != null) ? process.StandardOutput.BaseStream.CopyToAsync (new FileStream (OutFileName, FileMode.OpenOrCreate)) : null;
                    Task errTask = (ErrFileName != null) ? process.StandardError.BaseStream.CopyToAsync (new FileStream (ErrFileName, FileMode.OpenOrCreate)) : null;
                    List<Task> tasks = new List<Task> ();
                    if (outTask != null)
                        tasks.Add (outTask);
                    if (errTask != null)
                        tasks.Add (errTask);

                    IsRunning = true;
                    userInterface?.Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: process'{FileName}' started");

                    // manage all syntax tree debuggers in a detached task
                    _ = DebuggedPipeCtrlAsync (userInterface, cancellationToken.Token, process.Id);

                    // await draining tasks for all established redirections
                    userInterface?.Logger?.DebugLine ($"<AnglrDebuggerClientBridge>: wait for draining tasks");
                    await Task.WhenAll (tasks);
                    outTask?.Dispose ();
                    errTask?.Dispose ();

                    // await process termination
                    userInterface?.Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: process'{FileName}' wait until terminated");
                    await process.WaitForExitAsync (cancellationToken.Token);
                    process.Dispose ();
                    userInterface?.Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: process'{FileName}' terminated");

                    // cancel  all debugger tasks which are eventually stil running
                    cancellationToken.Cancel ();

                    IsRunning = false;
                }
                else
                    userInterface?.Logger?.WarnLine ($"<AnglrDebuggerClientBridge>: Program {info.FileName} not started");
            }
        }

        private int pipeCount = 0;

        private async Task DebuggedPipeCtrlAsync (IAnglrClientSideDebuggerInvoker userInterface, CancellationToken cancellationToken, int pid)
        {
            while (true)
            {
                ++pipeCount;
                // for every syntax tree being debugged create named pipe server stream distinguished by process id of process being debugged
                NamedPipeServerStream AnglrDebuggerServerStream = new NamedPipeServerStream ($"anglr-debugger-{pid}", PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Message, PipeOptions.Asynchronous);
                userInterface?.Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: server pipe {pipeCount} 'anglr-debugger-{pid}' created");

                try
                {
                    // wait for connection request. For every parsing task being executed by debugged process there should be one connection request
                    await AnglrDebuggerServerStream.WaitForConnectionAsync (cancellationToken);
                    userInterface?.Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: client pipe {pipeCount} connected");

                    // debug parsing with detached task
                    userInterface.InvokeRpcSession (pipeCount, AnglrDebuggerServerStream, cancellationToken);
                }
                catch (Exception e)
                {
                    LogException (userInterface, e);
                    break;
                }
            }
        }
    }

    public class AnglrDebuggerClientBridgeSet : ObservableCollection<AnglrDebuggerClientBridge> { }
}
