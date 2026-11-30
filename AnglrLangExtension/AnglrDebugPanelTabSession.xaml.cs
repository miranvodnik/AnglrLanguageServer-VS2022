using Anglr.Parser;
using Anglr.Parser.Core;
using Anglr.Parser.SyntaxTree;
using AnglrBreakPointDBLibrary;
using AnglrDebuggerBridge;
using AnglrDebuggerJsonRpcMessages;
using AnglrJsonRpcMethods;
using AnglrLibrary;
using AnglrLogLibrary;
using EnvDTE;
using Microsoft.VisualStudio.GraphModel.CodeSchema;
using Microsoft.VisualStudio.LanguageServer.Protocol;
using Microsoft.VisualStudio.Package;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.Text.Outlining;
using Microsoft.VisualStudio.Text.Projection;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Utilities;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Linq;
using StreamJsonRpc;
using StreamJsonRpc.Protocol;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.ComponentModel.Composition;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.IO;
using System.IO.Pipelines;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Timers;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.Windows.Threading;
using static System.Windows.Forms.AxHost;
using static System.Windows.Forms.VisualStyles.VisualStyleElement;
using static System.Windows.Forms.VisualStyles.VisualStyleElement.TaskbarClock;
using Color = System.Windows.Media.Color;
using Timer = System.Timers.Timer;
using ToolTip = System.Windows.Controls.ToolTip;
using UserControl = System.Windows.Controls.UserControl;

namespace AnglrLangExtension
{
    public class TabItemsSet : Dictionary<int, TabItem> { }
    public class AdornmentItems : Dictionary<int, UIElement> { }
    public class AnglrPdaStackCells : List<AnglrDebuggerGetPDAStackCell> { }
    public class AnglrPdaStateList : List<(int stackId, int state)> { }
    public class AnglrPdaStackCellSet : SortedDictionary<AnglrDebuggerGetPDAStackCell, AnglrPdaStateList>
    {
        public AnglrPdaStackCellSet () : base (new PDAStackCellComparer (false)) { }
    }

    [Export (typeof (IWpfTextViewMarginProvider))]
    [Name (PdaOutliningMargin.MarginName)]
    [MarginContainer (PredefinedMarginNames.Left)]
    [Order (After = PredefinedMarginNames.Glyph)]
    [ContentType ("anglr-dbg")]
    [TextViewRole (PredefinedTextViewRoles.Document)]
    internal sealed class PdaOutliningMarginProvider : IWpfTextViewMarginProvider
    {
        internal IAnglrLangService anglrLangService = ThreadHelper.JoinableTaskFactory.Run (() => AnglrLangExtensionPackage.Instance.GetServiceAsync (typeof (SAnglrLangService))) as IAnglrLangService;
        public IWpfTextViewMargin CreateMargin (IWpfTextViewHost host, IWpfTextViewMargin marginContainer)
        {
            return new PdaOutliningMargin (host.TextView, anglrLangService);
        }
    }

    internal sealed class PDAMarginControl : Canvas
    {
        private VisualCollection _visualCollection;
        public PDAMarginControl ()
        {
            _visualCollection = new VisualCollection (this);
        }
        protected override int VisualChildrenCount
        {
            get => _visualCollection.Count;
        }

        protected override Visual GetVisualChild (int index) => _visualCollection [index];
        public void AddVisual (Visual visual) => _visualCollection.Add (visual);
        public void DeleteVisual (Visual visual) => _visualCollection.Remove (visual);
        public void Clear () => _visualCollection.Clear ();
    }

    internal sealed class PdaOutliningMargin : IWpfTextViewMargin
    {
        private VisualCollection visuals;
        public const string MarginName = "PdaOutliningMargin";
        internal IAnglrLangService AnglrLangService { get; }
        internal IAnglrLogger Logger { get; }
        internal AnglrDebugPanelTabSession AnglrDebugPanel { get; }
        internal PDAMarginControl MarginControl { get; }
        internal IWpfTextView SourceView { get; }
        private readonly IAdornmentLayer layer;
        private AnglrDebuggerGetPDASnapshotResponse PDASnapshotResponse { get; set; }
        private readonly Brush brush;
        private readonly Pen pen;

        public PdaOutliningMargin (IWpfTextView view, IAnglrLangService anglrLangService)
        {
            AnglrLangService = anglrLangService;
            Logger = AnglrLangService?.AnglrLogger;
            SourceView = view;
            layer = SourceView.GetAdornmentLayer ("PdaCellAdornment");

            brush = new SolidColorBrush (Color.FromArgb (0x20, 0x00, 0x00, 0xff));
            brush.Freeze ();

            var penBrush = new SolidColorBrush (Colors.Red);
            penBrush.Freeze ();
            pen = new Pen (penBrush, 0.5);
            pen.Freeze ();

            MarginControl = new PDAMarginControl
            {
                Width = 50
            };

            SourceView.LayoutChanged += OnLayoutChanged;
            SourceView.Properties.TryGetProperty<AnglrDebugPanelTabSession> ("AnglrDebugPanelTabSession", out var anglrDebugPanelTabSession);
            if ((AnglrDebugPanel = anglrDebugPanelTabSession) != null)
            {
                Logger?.InfoLine ($"created PDA outlining margin, granted access to AnglrDebugPanelTabSession instance");
                AnglrDebugPanel.SnapshotChanged += AnglrDebugPanel_SnapshotChanged;
            }
            else
                Logger?.InfoLine ($"created PDA outlining margin, cannot access AnglrDebugPanelTabSession instance");
        }

        private void AnglrDebugPanel_SnapshotChanged (object sender, EventArgs e)
        {
            Logger?.InfoLine ($"PDA outlining margin: snapshot changed");
            PDASnapshotResponse = e as AnglrDebuggerGetPDASnapshotResponse;
            //Redraw (SourceView.BufferGraph.TopBuffer.CurrentSnapshot);
        }

        public IEnumerable<AnglrSelection> GetSpans (ITextSnapshot snapshot)
        {
            Logger?.InfoLine ("PDA stack outlining tagger: get tags");
            foreach (var stack in PDASnapshotResponse?.PDAStackSet)
            {
                foreach (var cell in stack.PDAStackCells)
                    yield return new AnglrSelection (cell.StartSpan, cell.EndSpan);
                yield break;
            }
        }

        public FrameworkElement VisualElement => MarginControl;

        public double MarginSize => MarginControl.Width;

        public bool Enabled => true;

        public ITextViewMargin GetTextViewMargin (string marginName)
            => marginName == MarginName ? this : null;

        public void Dispose ()
        {
            SourceView.LayoutChanged -= OnLayoutChanged;
        }

        private void OnLayoutChanged (object sender, TextViewLayoutChangedEventArgs e)
        {
            Logger?.InfoLine ($"PDA outlining margin: layout changed");
            Redraw (e.NewSnapshot);
        }

        private void Redraw (ITextSnapshot snapshot)
        {
            try
            {
                MarginControl.Clear ();
                layer.RemoveAllAdornments ();
                Logger?.DebugLine ($"*** CREATE VISUALS ***");
                GeneralTransform transform = SourceView.VisualElement.TransformToVisual (MarginControl);
                if (transform == null)
                {
                    Logger?.ErrorLine ($"cannot access transform");
                    return;
                }
                IWpfTextViewLineCollection textViewLines = SourceView.TextViewLines;
                ITextSnapshot textSnapshot = textViewLines.FormattedSpan.Snapshot;
                int firstLineNr = snapshot.GetLineNumberFromPosition (textViewLines.FormattedSpan.Start);
                int lineCount = textViewLines.Count;

                foreach (var stack in PDASnapshotResponse?.PDAStackSet)
                {
                    double reservedHeight = 17.0;
                    int spanLineNr = -1;
                    foreach (var cell in stack.PDAStackCells)
                    {
                        (int lineno, int column) StartSpan = cell.StartSpan;
                        (int lineno, int column) EndSpan = cell.EndSpan;
                        Logger?.DebugLine ($"\tspan: {StartSpan} - {EndSpan}");

                        if (EndSpan.lineno < firstLineNr)
                            continue;
                        if (firstLineNr + lineCount < StartSpan.lineno)
                            continue;

                        int lineNr = Math.Max (0, StartSpan.lineno - firstLineNr);
                        IWpfTextViewLine line = textViewLines [lineNr];
                        ITextSnapshotLine startSnapshotLine = snapshot.GetLineFromLineNumber (StartSpan.lineno);
                        ITextSnapshotLine endSnapshotLine = snapshot.GetLineFromLineNumber (EndSpan.lineno);
                        SnapshotPoint startSnapshotPoint = startSnapshotLine.Start + StartSpan.column;
                        SnapshotPoint endSnapshotPoint = endSnapshotLine.Start + EndSpan.column;
                        SnapshotSpan snapshotSpan = new SnapshotSpan (startSnapshotPoint, endSnapshotPoint);
                        snapshotSpan = snapshotSpan.TranslateTo (textSnapshot, SpanTrackingMode.EdgeInclusive);
                        Geometry geometry = textViewLines.GetLineMarkerGeometry (snapshotSpan);

                        var adornment = new PDAStateAdornment (this, cell, geometry);

                        if (StartSpan.lineno > spanLineNr)
                        {
                            spanLineNr = StartSpan.lineno;
                            reservedHeight = 0;
                        }

                        Point offset = transform.Transform (new Point (0.0, line.Top + reservedHeight - SourceView.ViewportTop));
                        adornment.Glyph.Offset = new Vector (0.0, offset.Y);
                        MarginControl.AddVisual (adornment.Glyph);

                        reservedHeight += PdaSpaceTagger.ReservedHeight;

                        if (geometry != null)
                        {
                            Canvas.SetLeft (adornment, geometry.Bounds.Left);
                            Canvas.SetTop (adornment, geometry.Bounds.Top);
                            layer.AddAdornment (AdornmentPositioningBehavior.ViewportRelative, snapshotSpan, null, adornment, null);
                        }

                    }
                }
            }
            catch (Exception ex)
            {
                Logger?.ErrorLine (ex, $"Redraw failed");
            }
        }
    }

    internal class PDAStateAdornment : Image
    {
        private Brush AdornmentBackgroundColor { get; }
        private Pen AdornmentEdgePen { get; }
        private Brush GlyphTextColor { get; }
        public double IconMargin { get; }
        public PdaOutliningMargin Margin { get; }
        public AnglrDebuggerGetPDAStackCell PDAStackCell { get; }
        public Geometry Geometry { get; }
        public DrawingVisual Glyph { get; private set; }
        internal IAnglrLogger Logger { get; }
        internal DispatcherTimer MouseMoveTimer { get; }
        internal ToolTip PdaAdornmentToolTip { get; }
        public PDAStateAdornment (PdaOutliningMargin margin, AnglrDebuggerGetPDAStackCell cell, Geometry geometry)
        {
            Margin = margin;
            PDAStackCell = cell;
            Geometry = geometry;
            Logger = margin?.Logger;

            AdornmentBackgroundColor = new SolidColorBrush (Color.FromArgb (0x10, 0x7f, 0x7f, 0x7f));
            AdornmentBackgroundColor.Freeze ();

            AdornmentEdgePen = new Pen (Brushes.Red, 0.5);
            AdornmentEdgePen.Freeze ();

            GlyphTextColor = new SolidColorBrush (Colors.Black);
            GlyphTextColor.Freeze ();

            IconMargin = 1.0;

            if (Geometry != null)
                Source = CreateAdornment ();
            Glyph = CreateGlyph ();

            PdaAdornmentToolTip = new ToolTip ();

            MouseMoveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds (500) };
            MouseMoveTimer.Tick += MouseMoveTimer_Tick;

            MouseMove += (s, e) => { CloseTip (); MouseMoveTimer.Stop (); MouseMoveTimer.Start (); };
            MouseLeave += (s, e) => { MouseMoveTimer.Stop (); CloseTip (); };
            MouseRightButtonUp += (s, e) =>
            {
                ContextMenu.PlacementTarget = this;
                ContextMenu.IsOpen = true;
                e.Handled = true;
            };

            ContextMenu = BuildContextMenu ();
            ContextMenuOpening += OnContextMenuOpening;
        }

        private System.Windows.Controls.ContextMenu BuildContextMenu ()
        {
            var menu = new System.Windows.Controls.ContextMenu ();

            var inspect = new System.Windows.Controls.MenuItem { Header = "Inspect PDA stack" };
            inspect.Click += (s, e) => { };
            menu.Items.Add (inspect);

            var copy = new System.Windows.Controls.MenuItem { Header = "Copy" };
            copy.Click += (s, e) => { };
            menu.Items.Add (copy);

            menu.Items.Add (new Separator ());

            var hide = new System.Windows.Controls.MenuItem { Header = "Hide", IsCheckable = true };
            hide.Click += (s, e) => { };
            menu.Items.Add (hide);

            return menu;
        }

        private void OnContextMenuOpening (object sender, ContextMenuEventArgs e)
        {
            // Enable/disable or rebuild items based on the adornment's current state.
            // Set e.Handled = true to suppress the menu entirely.
        }

        private void MouseMoveTimer_Tick (object sender, EventArgs e)
        {
            MouseMoveTimer.Stop ();
            PdaAdornmentToolTip.Content = $"state: {PDAStackCell.State}";
            PdaAdornmentToolTip.PlacementTarget = this;
            PdaAdornmentToolTip.Placement = PlacementMode.Mouse;
            PdaAdornmentToolTip.IsOpen = true;
        }
        private void CloseTip () => PdaAdornmentToolTip.IsOpen = false;

        private DrawingImage CreateAdornment ()
        {
            RectangleGeometry rectangleGeometry = new RectangleGeometry (Geometry.Bounds, 3.0, 3.0);
            var drawing = new GeometryDrawing (AdornmentBackgroundColor, AdornmentEdgePen, rectangleGeometry);
            drawing.Freeze ();

            var drawingImage = new DrawingImage (drawing);
            drawingImage.Freeze ();

            return drawingImage;
        }

        public DrawingVisual CreateGlyph ()
        {
            string info = $"\U0001f81f\U0001f81d{PDAStackCell.State,-6} {PDAStackCell.Code,-6} {PDAStackCell.Name}";
            DrawingVisual visual = new DrawingVisual ();
            using (var dc = visual.RenderOpen ())
            {
                FormattedText text = new FormattedText
                (
                    info,
                    CultureInfo.InvariantCulture,
                    System.Windows.FlowDirection.LeftToRight,
                    new Typeface ("Consolas"),
                    14,
                    GlyphTextColor,
                    1.0
                );
                double width = text.Width;
                double height = text.Height;

                Brush brush = new SolidColorBrush (Colors.LightBlue);
                brush.Opacity = 0.10;
                brush.Freeze ();
                dc.DrawRoundedRectangle
                    (
                        brush,
                        AdornmentEdgePen,
                        new Rect (0, 0, width + 2 * IconMargin, height + 2 * IconMargin),
                        2 * IconMargin,
                        2 * IconMargin
                    );
                dc.DrawText (text, new Point (IconMargin, IconMargin));
            }
            visual.Drawing.Freeze ();
            return visual;
        }
    }

    [Export (typeof (IViewTaggerProvider))]
    [ContentType ("anglr-dbg")]
    [TextViewRole (PredefinedTextViewRoles.Document)]
    [TagType (typeof (SpaceNegotiatingAdornmentTag))]
    [Name ("PdaInterLineSpaceTaggerProvider")]
    internal sealed class PdaSpaceTaggerProvider : IViewTaggerProvider
    {
        // Shared between tagger and drawer: lets the drawer ask a line "do you carry one of our tags?"
        internal static readonly object ProviderTag = new object ();
        internal IAnglrLangService anglrLangService = ThreadHelper.JoinableTaskFactory.Run (() => AnglrLangExtensionPackage.Instance.GetServiceAsync (typeof (SAnglrLangService))) as IAnglrLangService;

        public ITagger<T> CreateTagger<T> (ITextView textView, ITextBuffer buffer) where T : ITag
        {
            return buffer.Properties.GetOrCreateSingletonProperty (
                () => new PdaSpaceTagger (textView, buffer, anglrLangService)) as ITagger<T>;
        }
    }

    internal sealed class PdaSpaceTagger : ITagger<SpaceNegotiatingAdornmentTag>
    {
        internal const double ReservedHeight = 17.0; // pixels of extra room below the line

        internal ITextView SourceView { get; }
        internal ITextBuffer TextBuffer { get; }
        public event EventHandler<SnapshotSpanEventArgs> TagsChanged;
        internal IAnglrLangService AnglrLangService { get; }
        internal IAnglrLogger Logger { get; }
        internal AnglrDebugPanelTabSession AnglrDebugPanel { get; private set; }

        public PdaSpaceTagger (ITextView textView, ITextBuffer buffer, IAnglrLangService anglrLangService)
        {
            SourceView = textView;
            TextBuffer = buffer;
            AnglrLangService = anglrLangService;
            Logger = AnglrLangService?.AnglrLogger;

            TextBuffer.Changed += (s, e) =>
            {
                var snap = e.After;
                TagsChanged?.Invoke (this, new SnapshotSpanEventArgs (new SnapshotSpan (snap, 0, snap.Length)));
            };
            SourceView.LayoutChanged += OnLayoutChanged;
            SourceView.Properties.TryGetProperty<AnglrDebugPanelTabSession> ("AnglrDebugPanelTabSession", out var anglrDebugPanelTabSession);
            if ((AnglrDebugPanel = anglrDebugPanelTabSession) != null)
            {
                Logger?.InfoLine ($"created PDA space negotiating adornment, granted access to AnglrDebugPanelTabSession instance");
                AnglrDebugPanel.SnapshotChanged += AnglrDebugPanel_SnapshotChanged;
            }
            else
                Logger?.WarnLine ($"created PDA space negotiating adornment, cannot access AnglrDebugPanelTabSession instance");
        }

        private void OnLayoutChanged (object sender, TextViewLayoutChangedEventArgs e)
        {
            Logger?.InfoLine ($"PDA space negotiating adornment: layout changed");
            //Redraw (e.NewSnapshot);
        }

        private void AnglrDebugPanel_SnapshotChanged (object sender, EventArgs e)
        {
            Logger?.InfoLine ($"PDA space negotiating adornment: snapshot changed");
            //Redraw (SourceView.TextBuffer.CurrentSnapshot);
        }

        public IEnumerable<ITagSpan<SpaceNegotiatingAdornmentTag>> GetTags (NormalizedSnapshotSpanCollection spans)
        {
            Logger?.InfoLine ($"*** GET SPACE TAGS ***");
            if (AnglrDebugPanel == null)
            {
                SourceView.Properties.TryGetProperty<AnglrDebugPanelTabSession> ("AnglrDebugPanelTabSession", out var anglrDebugPanelTabSession);
                if ((AnglrDebugPanel = anglrDebugPanelTabSession) != null)
                {
                    Logger?.InfoLine ($"created PDA space negotiating adornment, granted access to AnglrDebugPanelTabSession instance");
                    AnglrDebugPanel.SnapshotChanged += AnglrDebugPanel_SnapshotChanged;
                }
                else
                    Logger?.WarnLine ($"created PDA space negotiating adornment, cannot access AnglrDebugPanelTabSession instance");
            }
            ITextSnapshot snapshot = TextBuffer.CurrentSnapshot;
            foreach (var stack in AnglrDebugPanel?.GetPDASnapshotResponse?.PDAStackSet)
            {
                foreach (var cell in stack.PDAStackCells)
                {
                    (int lineno, int column) StartSpan = cell.StartSpan;
                    (int lineno, int column) EndSpan = cell.EndSpan;

                    ITextSnapshotLine startSnapshotLine = snapshot.GetLineFromLineNumber (StartSpan.lineno);
                    ITextSnapshotLine endSnapshotLine = snapshot.GetLineFromLineNumber (EndSpan.lineno);
                    SnapshotPoint startSnapshotPoint = startSnapshotLine.Start + StartSpan.column;
                    SnapshotPoint endSnapshotPoint = endSnapshotLine.Start + EndSpan.column;
                    SnapshotSpan snapshotSpan = new SnapshotSpan (startSnapshotPoint, endSnapshotPoint);
                    if (!spans.IntersectsWith (snapshotSpan))
                        continue;

                    int lineLength = endSnapshotLine.Length;
                    if ((StartSpan == EndSpan) && (lineLength > 0) && (EndSpan.column == lineLength))
                        cell.StartSpan = cell.EndSpan = (StartSpan.lineno + 1, 0);
                }

                int lineNr = -1;
                AnglrPdaStackCells stackCells = new AnglrPdaStackCells ();
                SnapshotPoint snapshotPoint = new SnapshotPoint ();
                foreach (var cell in stack.PDAStackCells)
                {
                    (int lineno, int column) StartSpan = cell.StartSpan;
                    (int lineno, int column) EndSpan = cell.EndSpan;

                    ITextSnapshotLine startSnapshotLine = snapshot.GetLineFromLineNumber (StartSpan.lineno);
                    ITextSnapshotLine endSnapshotLine = snapshot.GetLineFromLineNumber (EndSpan.lineno);
                    SnapshotPoint startSnapshotPoint = startSnapshotLine.Start + StartSpan.column;
                    SnapshotPoint endSnapshotPoint = endSnapshotLine.Start + EndSpan.column;
                    SnapshotSpan snapshotSpan = new SnapshotSpan (startSnapshotPoint, endSnapshotPoint);
                    if (!spans.IntersectsWith (snapshotSpan))
                        continue;

                    if (StartSpan.lineno > lineNr)
                    {
                        if (stackCells.Count > 0)
                        {
                            foreach (var c in stackCells)
                                Logger?.InfoLine ($"\tspace tag at: {c.StartSpan} - {c.EndSpan}, state = {c.State}");
                            var tag = new PdaSpaceAdornmentTag (
                                stackCells,
                                width: 0,
                                topSpace: ReservedHeight * stackCells.Count,
                                baseline: 0,
                                textHeight: 0,
                                bottomSpace: 0,
                                affinity: PositionAffinity.Predecessor,
                                identityTag: new object (),
                                providerTag: PdaSpaceTaggerProvider.ProviderTag);

                            yield return new TagSpan<SpaceNegotiatingAdornmentTag> (new SnapshotSpan (snapshotPoint, 0), tag);
                        }
                        stackCells = new AnglrPdaStackCells ();
                        lineNr = StartSpan.lineno;
                        snapshotPoint = startSnapshotPoint;
                    }
                    stackCells.Add (cell);
                }
                if (stackCells.Count > 0)
                {
                    foreach (var c in stackCells)
                        Logger?.InfoLine ($"\tspace tag at: {c.StartSpan} - {c.EndSpan}, state = {c.State}");
                    var tag = new PdaSpaceAdornmentTag (
                        stackCells,
                        width: 0,
                        topSpace: ReservedHeight * stackCells.Count,
                        baseline: 0,
                        textHeight: 0,
                        bottomSpace: 0,
                        affinity: PositionAffinity.Predecessor,
                        identityTag: new object (),
                        providerTag: PdaSpaceTaggerProvider.ProviderTag);

                    yield return new TagSpan<SpaceNegotiatingAdornmentTag> (new SnapshotSpan (snapshotPoint, 0), tag);
                }
            }
        }
    }

    internal class PdaSpaceAdornmentTag : SpaceNegotiatingAdornmentTag
    {
        public int HashCode { get; }
        public AnglrPdaStackCells PDAStackCells { get; }
        public PdaSpaceAdornmentTag (AnglrPdaStackCells pdaStackCells, double width, double topSpace, double baseline, double textHeight, double bottomSpace, PositionAffinity affinity, object identityTag, object providerTag) :
            base (width, topSpace, baseline, textHeight, bottomSpace, affinity, identityTag, providerTag)
        {
            foreach (var stackCell in PDAStackCells = pdaStackCells)
                HashCode *= stackCell.State + 1;
        }
    }

    internal class PdaSpaceAdornmentTagEqualityComparator : IEqualityComparer<PdaSpaceAdornmentTag>
    {
        public bool Equals (PdaSpaceAdornmentTag x, PdaSpaceAdornmentTag y)
        {
            AnglrPdaStackCells xcells = x.PDAStackCells;
            AnglrPdaStackCells ycells = y.PDAStackCells;
            if (xcells.Count != ycells.Count)
                return false;
            IEnumerator xenum = xcells.GetEnumerator ();
            IEnumerator yenum = ycells.GetEnumerator ();
            while (xenum.MoveNext () && yenum.MoveNext ())
            {
                if (xenum.Current != yenum.Current)
                    return false;
            }
            return true;
        }

        public int GetHashCode (PdaSpaceAdornmentTag obj) => obj.HashCode;
    }

    internal class PDAStackCellEqualityComparer : IEqualityComparer<AnglrDebuggerGetPDAStackCell>
    {
        public bool CompareStates { get; set; }
        public PDAStackCellEqualityComparer (bool compareStates = true) => CompareStates = compareStates;
        public bool Equals (AnglrDebuggerGetPDAStackCell x, AnglrDebuggerGetPDAStackCell y)
        {
            if (CompareStates)
            {
                if (x.State != y.State)
                    return false;
            }
            if ((x.StartSpan != y.StartSpan) || (x.EndSpan != y.EndSpan))
                return false;

            return true;
        }

        public int GetHashCode (AnglrDebuggerGetPDAStackCell obj) => obj.State;
    }

    /// <summary>
    /// Interaction logic for AnglrDebugPanelTabSession.xaml
    /// </summary>
    public partial class AnglrDebugPanelTabSession : UserControl, IAnglrClientSideDebugger
    {
        public static readonly string [] PredefinedViewRoles = new string []
        {
                PredefinedTextViewRoles.Document,
                PredefinedTextViewRoles.Structured,
                PredefinedTextViewRoles.Interactive,
                PredefinedTextViewRoles.Analyzable,
                PredefinedTextViewRoles.Zoomable
        };
        public int MagicNumber { get; private set; }
        public AnglrLangDictionaryItem DictionaryItem { get; private set; }
        public JsonRpc Rpc { get; set; }

        public IAnglrLogger Logger { get; private set; }

        private IAnglrLangService anglrLangService;

        private SemaphoreSlim Semaphore { get; }
        private TabItemsSet tabItems;
        private AdornmentItems adornmentItems;
        private ITextBuffer TextBuffer { get; }
        private IProjectionBuffer ProjectionBuffer { get; }
        private IWpfTextView WpfTextView { get; }
        private IWpfTextViewHost WpfTextViewHost { get; }
        private UIElement UIElement { get; }
        private IEditorOperations EditorOperations { get; }
        private bool AutoScroll { get; }

        private readonly IAdornmentLayer layer;
        private readonly Brush brush;
        private readonly Pen pen;
        public event EventHandler SnapshotChanged;
        public AnglrDebuggerGetPDASnapshotResponse GetPDASnapshotResponse { get; private set; }

        public AnglrDebugPanelTabSession (IAnglrLangService anglrLangService)
        {
            InitializeComponent ();

            this.anglrLangService = anglrLangService;
            Logger = anglrLangService?.AnglrLogger ?? new VoidAnglrLogger ();

            Logger?.InfoLine ($"AnglrDebugPanelSession created ");

            Semaphore = new SemaphoreSlim (1);
            tabItems = new TabItemsSet ();
            adornmentItems = new AdornmentItems ();

            var anglrDbgContentType = anglrLangService.ContentTypeRegistryService.GetContentType ("anglr-dbg");

            if (anglrDbgContentType != null)
                Logger?.InfoLine ($"anglr-dbg content type loaded");
            else
                Logger?.InfoLine ($"anglr-dbg content type not loaded");

            if (anglrDbgContentType != null)
                TextBuffer = anglrLangService?.TextBufferFactoryService?.CreateTextBuffer (anglrDbgContentType);
            else
                TextBuffer = anglrLangService?.TextBufferFactoryService?.CreateTextBuffer ();

            TextBuffer.Properties.AddProperty ("AnglrDebugPanelTabSession", this);

            foreach (var role in anglrLangService?.TextEditorFactoryService?.DefaultRoles)
            {
                Logger?.InfoLine ($"default role: {role}");
            }

            ITextSnapshot snapshot = TextBuffer.CurrentSnapshot;
            var whole = new SnapshotSpan (snapshot, 0, snapshot.Length);
            var span = snapshot.CreateTrackingSpan (whole, SpanTrackingMode.EdgeInclusive);
            ProjectionBuffer = anglrLangService?.ProjectionBufferFactoryService.CreateProjectionBuffer
            (
                null,
                new List<Object> { span },
                ProjectionBufferOptions.None,
                TextBuffer.ContentType
            );

            var roles = anglrLangService?.TextEditorFactoryService?.CreateTextViewRoleSet (PredefinedViewRoles);

            WpfTextView = anglrLangService?.TextEditorFactoryService?.CreateTextView (ProjectionBuffer, roles);
            WpfTextView.Properties.AddProperty ("AnglrDebugPanelTabSession", this);
            WpfTextView.LayoutChanged += WpfTextView_LayoutChanged;
            WpfTextViewHost = anglrLangService?.TextEditorFactoryService?.CreateTextViewHost (WpfTextView, true);
            UIElement = WpfTextViewHost.HostControl;
            pdaSnapshotText.Children.Add (UIElement);

            WpfTextView.Options.SetOptionValue (DefaultTextViewOptions.ViewProhibitUserInputId, false);
            WpfTextView.Options.SetOptionValue (DefaultTextViewHostOptions.LineNumberMarginId, true);
            WpfTextView.Options.SetOptionValue (DefaultTextViewHostOptions.OutliningMarginId, false);

            this.layer = WpfTextView.GetAdornmentLayer ("PdaCellAdornment");

            EditorOperations = anglrLangService?.EditorOperationsFactoryService.GetEditorOperations (WpfTextView);

            this.brush = new SolidColorBrush (Color.FromArgb (0x20, 0x00, 0x00, 0xff));
            this.brush.Freeze ();

            var penBrush = new SolidColorBrush (Colors.Red);
            penBrush.Freeze ();
            this.pen = new Pen (penBrush, 0.5);
            this.pen.Freeze ();

            AutoScroll = true;

            CreateElisionBuffer (anglrLangService);
        }

        private void CreateElisionBuffer (IAnglrLangService anglrLangService)
        {
            var projectionBufferFactoryService = anglrLangService?.ProjectionBufferFactoryService;
            if (projectionBufferFactoryService != null)
            {
                Logger?.InfoLine ($"projection buffer factory created");
                if (true)
                {
                    ITextSnapshot snapshot = TextBuffer.CurrentSnapshot;
                    var whole = new SnapshotSpan (snapshot, 0, snapshot.Length);
                    IElisionBuffer elisionBuffer = projectionBufferFactoryService?.CreateElisionBuffer
                    (
                        null,
                        new NormalizedSnapshotSpanCollection (whole),
                        ElisionBufferOptions.FillInMappingMode
                    );
                    SnapshotSpan snapshotSpan = new SnapshotSpan (TextBuffer.CurrentSnapshot, 0, TextBuffer.CurrentSnapshot.Length);
                    IProjectionBuffer projectionBuffer = projectionBufferFactoryService?.CreateProjectionBuffer
                    (
                        null,
                        new List<Object> { TextBuffer.CurrentSnapshot.CreateTrackingSpan (whole, SpanTrackingMode.EdgeInclusive) },
                        ProjectionBufferOptions.None
                    );
                    foreach (var ss in projectionBuffer.CurrentSnapshot.SourceSnapshots)
                    {
                        foreach (var line in ss.Lines)
                        {
                        }
                    }
                    if (elisionBuffer != null)
                        Logger?.InfoLine ($"elision buffer created");
                    else
                        Logger?.InfoLine ($"elision buffer not created");
                    if (projectionBuffer != null)
                        Logger?.InfoLine ($"projection buffer created");
                    else
                        Logger?.InfoLine ($"projection buffer not created");
                }
            }
            else
                Logger?.InfoLine ($"projection buffer factory not created");
        }

        private void WpfTextView_LayoutChanged (object sender, TextViewLayoutChangedEventArgs e)
        {
            ITextSnapshot snapshot = TextBuffer.CurrentSnapshot;
            SnapshotSpan entireBuffer = new SnapshotSpan (snapshot, 0, snapshot.Length);

            Logger?.InfoLine ($"layout changed, adorments count = {adornmentItems.Count}");
            foreach (var cell in adornmentItems)
            {
                Logger?.InfoLine ($"layout changed: add adornment nr.: {cell.Key}, size: {cell.Value.RenderSize}");
                layer.AddAdornment (AdornmentPositioningBehavior.TextRelative, entireBuffer, null, cell.Value, null);
            }
        }

        public async Task InvokeRpcSessionAsync (int count, Stream pipe, CancellationToken token)
        {
            Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: rpc channel {count} trying to attach");
            Rpc = JsonRpc.Attach (pipe, pipe, new AnglrClientSideDebuggerJsonRpcMessagesHandler (this));
            Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: rpc channel {count} created");
            Rpc.Disconnected += Rpc_Disconnected;
            await Rpc.Completion;
            Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: rpc channel {count} completed");
            Rpc.Dispose ();
            Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: rpc channel {count} disposed");
            Rpc = null;
            continueButton.IsEnabled = true;
        }

        private void Rpc_Disconnected (object sender, JsonRpcDisconnectedEventArgs e)
        {
            Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: RPC disconnected, reason: {e.Reason}");
        }

        public async Task LogMessageHandler (object sender, EventArgs e)
        {
            try
            {
                AnglrDebuggerLogRequest logMessageRequest = e as AnglrDebuggerLogRequest;
                if (logMessageRequest == null)
                    return;

                Logger?.Log ((AnglrLogLevel) logMessageRequest.LogLevel, logMessageRequest.Message);
            }
            catch (Exception ex)
            {
            }
        }

        public async Task<AnglrDebuggerConnectResponse> ConnectMessageHandler (object sender, EventArgs e)
        {
            try
            {
                AnglrDebuggerConnectRequest connectMessageRequest = e as AnglrDebuggerConnectRequest;
                if (connectMessageRequest == null)
                {
                    Logger?.DebugLine ($"connect (null request)");
                    return null;
                }
                Logger?.InfoLine ($"connect ({connectMessageRequest.SequenceNr})");
                object [] info = connectMessageRequest.Info;
                if (info != null)
                {
                    foreach (object item in info)
                        if (item != null)
                            Logger?.DebugLine ($"connect info: {item as string}");
                }

                MagicNumber = connectMessageRequest.MagicNumber.HasValue ? connectMessageRequest.MagicNumber.Value : -1;
                AnglrBreakPointDBChunk chunk = null;
                if (!AnglrBreakPointDB.Get (MagicNumber, out chunk))
                    chunk = new AnglrBreakPointDBChunk ();
                chunk.Changed = false;
                if ((DictionaryItem = AnglrLangDictionary.GetItem (MagicNumber)) == null)
                    Logger?.WarnLine ($"Anglr file mismatch. Please load anglr file used to create debugged process");
                Logger.InfoLine ($"connect request: magic nr. = {MagicNumber}, db chunk = {JsonConvert.SerializeObject (chunk)}");

                return new AnglrDebuggerConnectResponse ()
                {
                    SequenceNr = connectMessageRequest.SequenceNr,
                    Valid = (DictionaryItem != null),
                    BreakPointDB = JsonConvert.SerializeObject (chunk)
                };
            }
            catch (Exception ex)
            {
                Logger?.ErrorLine (ex, $"ConnectMessageHandler exception");
                return null;
            }
        }

        public async Task SyntaxErrorMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerSyntaxErrorRequest syntaxErrorMessageRequest = e as AnglrDebuggerSyntaxErrorRequest;
            if (syntaxErrorMessageRequest == null)
                return;
            Logger?.InfoLine ($"syntax error ({syntaxErrorMessageRequest.SequenceNr})");
        }

        public async Task ShiftStepMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerShiftStepRequest shiftStepMessageRequest = e as AnglrDebuggerShiftStepRequest;
            if (shiftStepMessageRequest == null)
                return;
            Logger?.InfoLine ($"shift ({shiftStepMessageRequest.SequenceNr})");
        }

        public async Task ReduceStepMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerReduceStepRequest reduceStepMessageRequest = e as AnglrDebuggerReduceStepRequest;
            if (reduceStepMessageRequest == null)
                return;
            Logger?.InfoLine ($"reduce ({reduceStepMessageRequest.SequenceNr})");
        }

        public async Task SplitStepMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerSplitStepRequest splitStepMessageRequest = e as AnglrDebuggerSplitStepRequest;
            if (splitStepMessageRequest == null)
                return;
            Logger?.InfoLine ($"split ({splitStepMessageRequest.OldStackNr})");
        }

        public async Task LoopStepMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerLoopStepRequest loopStepMessageRequest = e as AnglrDebuggerLoopStepRequest;
            if (loopStepMessageRequest == null)
                return;
            Logger?.InfoLine ($"loop ({loopStepMessageRequest.SequenceNr})");
        }

        public async Task JoinMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerJoinRequest joinMessageRequest = e as AnglrDebuggerJoinRequest;
            if (joinMessageRequest == null)
                return;
            Logger?.InfoLine ($"join ({joinMessageRequest.SequenceNr})");
        }

        public async Task FinalStepMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerFinalStepRequest finalStepMessageRequest = e as AnglrDebuggerFinalStepRequest;
            if (finalStepMessageRequest == null)
                return;
            Logger?.InfoLine ($"final ({finalStepMessageRequest.SequenceNr})");
        }

        public async Task StopParserMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerStopParserRequest stopParserMessageRequest = e as AnglrDebuggerStopParserRequest;
            if (stopParserMessageRequest == null)
                return;
            Logger?.InfoLine ($"stop ({stopParserMessageRequest.SequenceNr})");
        }

        public async Task DbgBreakPointHitMessageHandler (object sender, EventArgs e)
        {
            AnglrDebuggerDbgBreakPointHitRequest dbgBreakPointHitRequest = e as AnglrDebuggerDbgBreakPointHitRequest;
            if (dbgBreakPointHitRequest == null)
            {
                Logger?.InfoLine ($"break-point hit (null request)");
                return;
            }

            GetPDASnapshotResponse = await Rpc.InvokeAsync<AnglrDebuggerGetPDASnapshotResponse>
            (
                AnglrDebuggerJsonRpcMessageNames.GetPDASnapshotMessageName,
                new AnglrDebuggerGetPDASnapshotRequest ()
                {
                    SequenceNr = dbgBreakPointHitRequest.SequenceNr
                }
            );
            if (GetPDASnapshotResponse == null)
            {
                Logger?.InfoLine ($"break-point hit (null snapshot)");
                return;
            }

            try
            {
                await Semaphore.WaitAsync ();
                Logger?.InfoLine ($"break-point hit ({dbgBreakPointHitRequest.SequenceNr})");
                Logger?.DebugLine ($"*** START OF DELTA SOURCE TEXT POSITION = {GetPDASnapshotResponse.StartSpan} ***\n");
                Logger?.DebugLine ($"{GetPDASnapshotResponse.DeltaSourceText}");
                Logger?.DebugLine ($"\n*** END   OF DELTA SOURCE TEXT POSITION = {GetPDASnapshotResponse.EndSpan} ***");

                Dictionary<int, AnglrPDAViableSet> viableSets = new Dictionary<int, AnglrPDAViableSet> ();

                AnalyzePdaStateSpans ();
                AnglrGetPdaSnapshotResponse pdaSnapshotResponse = await InvokePdaSnapshotRequest ();

                if (pdaSnapshotResponse != null)
                {
                    JsonSerializerSettings settings = new JsonSerializerSettings
                    {
                        TypeNameHandling = TypeNameHandling.All,
                        ReferenceLoopHandling = ReferenceLoopHandling.Ignore,
                        MaxDepth = null
                    };
                    try
                    {
                        Logger?.InfoLine ($"PDA snapshot response:");
                        foreach (var stackInfo in pdaSnapshotResponse.StackInfos)
                        {
                            Logger?.InfoLine ($"\tstack: {stackInfo.StackNumber}");
                            Logger?.InfoLine ($"\tjson:  {stackInfo.JsonData}");
                            if (true)
                            {
                                Dictionary<int, List<PdaRhsProduction>> stackConfigSet = JsonConvert.DeserializeObject<Dictionary<int, List<PdaRhsProduction>>> (stackInfo.JsonData, settings);
                                foreach (var stackConfig in stackConfigSet)
                                {
                                    Logger?.InfoLine ($"\tstate {stackConfig.Key}");
                                    foreach (var transition in stackConfig.Value)
                                        Logger?.InfoLine ($"\t\t{transition}");
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Logger?.ErrorLine (ex, $"\tjson data deserialization failed");
                    }
                }
                else
                    Logger?.InfoLine ($"PDA snapshot response == null");

                foreach (var stack in GetPDASnapshotResponse.PDAStackSet)
                {
                    if (true)
                    {
                        AnglrPDAViableSet pdaSetList = await AnalyzePDAStack (stack);
                        AnglrPDAViableSet pdaReducedList = pdaSetList.ReducePDASnapshot ();
                        viableSets [stack.PDAStackId] = pdaReducedList;
                    }
                    else
                        viableSets [stack.PDAStackId] = null;
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync ();

                adornmentItems.Clear ();

                AppendText (GetPDASnapshotResponse.DeltaSourceText);
                SnapshotChanged?.Invoke (this, GetPDASnapshotResponse);

                TabItemsSet newTabItems = new TabItemsSet ();
                foreach (var stack in GetPDASnapshotResponse.PDAStackSet)
                {
                    if (stack == null)
                        continue;
                    Logger?.DebugLine ($"stack ({stack.PDAStackId})");
                    Logger?.DebugLine ($"state\tcode\tname\t\tvalue");
                    foreach (var cell in stack.PDAStackCells)
                    {
                        Logger?.DebugLine ($"\t{cell.State}\t{cell.Code}\t\t{cell.Name}\t\t{cell.Value}");
                        Logger?.DebugLine ($"\t\t{new AnglrSelection (cell.StartSpan, cell.EndSpan)}");
                    }
                    AnglrPDAViableSet pdaReducedList = viableSets [stack.PDAStackId];
                    AnglrPDASet pdaSet = null;
                    if (true)
                    {
                        //foreach (var pda in pdaReducedList)
                        //    pda?.Display ("PDA CELL STATE");
                        foreach (var pda in pdaReducedList)
                        {
                            pdaSet = pda;
                            break;
                        }
                    }

                    AnglrPDASnapshotViewerTab viewerTab = null;
                    if (!tabItems.TryGetValue (stack.PDAStackId, out var tabItem))
                    {
                        tabItem = new TabItem ();
                        viewerTab = new AnglrPDASnapshotViewerTab (Logger, stack, this);
                        tabItem.Content = viewerTab;
                        tabItem.Tag = stack.PDAStackId;
                        tabItem.Header = $"PDA {stack.PDAStackId}";
                        pdaSnapshotTabs.Items.Add (tabItem);
                    }
                    else
                    {
                        viewerTab = tabItem.Content as AnglrPDASnapshotViewerTab;
                        viewerTab.Refresh (stack, false);
                    }
                    newTabItems [stack.PDAStackId] = tabItem;

                    if (pdaSet != null)
                    {
                        AnglrPDASnapshotDrawing pdaShapshotDrawing = new AnglrPDASnapshotDrawing (Logger, pdaSet);
                        pdaShapshotDrawing.Draw ();
                        pdaShapshotDrawing.Offset = new Vector (0, 0);
                        pdaShapshotDrawing.ComputeVisualBounds ();

                        AnglrParserPartDrawingCanvas drawingCanvas = viewerTab.pdaSnapshotVisual;
                        drawingCanvas.Logger = Logger;
                        drawingCanvas.Clear ();
                        drawingCanvas.AddVisual (pdaShapshotDrawing);
                        drawingCanvas.Width = pdaShapshotDrawing.Width;
                        drawingCanvas.Height = pdaShapshotDrawing.Height;
                        drawingCanvas.InvalidateVisual ();

                        CreateVisuals (stack);
                    }
                }

                foreach (var key in tabItems.Keys)
                    if (!newTabItems.TryGetValue (key, out var item))
                    {
                        Logger?.DebugLine ($"remove tab item {key}");
                        pdaSnapshotTabs.Items.Remove (tabItems [key]);
                    }

                tabItems = newTabItems;

                Logger?.DebugLine<TabItemsSet>
                (
                    (data) =>
                    {
                        string message = $"tab items:";
                        foreach (var item in data)
                            message += $" {item.Key}";
                        return message;
                    },
                    tabItems
                );
            }
            catch (Exception ex)
            {
                Logger?.ErrorLine (ex, $"break-point handler exception");
            }
            finally
            {
                Semaphore.Release ();
                continueButton.IsEnabled = true;
            }
        }

        private async Task<AnglrGetPdaSnapshotResponse> InvokePdaSnapshotRequest ()
        {
            AnglrGetPdaSnapshotRequest pdaSnapshotRequest = new AnglrGetPdaSnapshotRequest ()
            {
                TextDocument = new TextDocumentIdentifier ()
                {
                    Uri = null
                },
                MagicNr = MagicNumber
            };
            pdaSnapshotRequest.StackInfos = new AnglrGetPdaSnapshotStackRequestInfo [GetPDASnapshotResponse.PDAStackSet.Length];
            int stackCounter = 0;
            foreach (var stack in GetPDASnapshotResponse.PDAStackSet)
            {
                AnglrGetPdaSnapshotStackRequestInfo pdaSnapshotStackInfo =
                    pdaSnapshotRequest.StackInfos [stackCounter++] = new AnglrGetPdaSnapshotStackRequestInfo ();
                pdaSnapshotStackInfo.StackNumber = stack.PDAStackId;
                pdaSnapshotStackInfo.StateNumbers = stack.PDAStackCells.Select (cell => cell.State).ToArray ();
            }

            return await anglrLangService?.InvokeGetPdaSnapshot (pdaSnapshotRequest);
        }

        private void AnalyzePdaStateSpans ()
        {
            AnglrPdaStackCells commonCells = new AnglrPdaStackCells ();
            AnglrPdaStackCellSet otherCells = new AnglrPdaStackCellSet ();
            PDAStackCellEqualityComparer comparer = new PDAStackCellEqualityComparer ();
            AnglrDebuggerGetPDAStack [] PDAStackSet = GetPDASnapshotResponse.PDAStackSet;
            int pdaStackSetSize = PDAStackSet.Length;
            if (pdaStackSetSize <= 0)
                return;

            int prefixLength = PDAStackSet [0].PDAStackCells.Length;
            int maxLength = PDAStackSet [0].PDAStackCells.Length;
            for (int i = 0; i < pdaStackSetSize; ++i)
            {
                AnglrDebuggerGetPDAStack stacki = PDAStackSet [i];
                if (stacki.PDAStackCells.Length > maxLength)
                    maxLength = stacki.PDAStackCells.Length;
                for (int j = i + 1; j < pdaStackSetSize; ++j)
                {
                    int length;
                    AnglrDebuggerGetPDAStack stackj = PDAStackSet [j];
                    for (length = 0; (length < stacki.PDAStackCells.Length) && (length < stackj.PDAStackCells.Length); ++length)
                    {
                        AnglrDebuggerGetPDAStackCell celli = stacki.PDAStackCells [length];
                        AnglrDebuggerGetPDAStackCell cellj = stackj.PDAStackCells [length];
                        if (!comparer.Equals (celli, cellj))
                            break;
                    }
                    if (length < prefixLength)
                        prefixLength = length;
                }
            }

            if (maxLength != prefixLength)
                Logger?.InfoLine ($"common prefix length = {prefixLength}, max length = {maxLength}, stack set size = {pdaStackSetSize}");

            for (int i = 0; i < prefixLength; ++i)
                commonCells.Add (PDAStackSet [0].PDAStackCells [i]);

            for (int i = 0; i < pdaStackSetSize; ++i)
            {
                AnglrDebuggerGetPDAStack stack = PDAStackSet [i];
                for (int j = prefixLength; j < stack.PDAStackCells.Length; ++j)
                {
                    AnglrDebuggerGetPDAStackCell cell = stack.PDAStackCells [j];
                    if (!otherCells.TryGetValue (cell, out var states))
                        otherCells [cell] = states = new AnglrPdaStateList ();
                    states.Add ((stack.PDAStackId, cell.State));
                }
            }

            Logger?.InfoLine ($"common spans:");
            foreach (var cell in commonCells)
                Logger?.InfoLine ($"\t{cell.StartSpan} - {cell.EndSpan}");
            Logger?.InfoLine ($"other spans:");
            foreach (var cell in otherCells.Keys)
            {
                var states = otherCells [cell];
                Logger?.InfoLine ($"\t{cell.StartSpan} - {cell.EndSpan}");
                foreach (var state in states)
                    Logger?.InfoLine ($"\t\t{state.stackId}, {state.state}");
            }
        }

        private void AppendText (string text)
        {
            using (var edit = TextBuffer.CreateEdit ())
            {
                edit.Insert (
                    TextBuffer.CurrentSnapshot.Length,
                    text ?? "");

                edit.Apply ();
            }

            ITextSnapshot snapshot = TextBuffer.CurrentSnapshot;
            var whole = new SnapshotSpan (snapshot, 0, snapshot.Length);
            var span = snapshot.CreateTrackingSpan (whole, SpanTrackingMode.EdgeInclusive);

            ProjectionBuffer.ReplaceSpans (0, 1, new List<Object> { span }, EditOptions.None, null);

            if (AutoScroll)
            {
                var point = new SnapshotPoint (ProjectionBuffer.CurrentSnapshot, ProjectionBuffer.CurrentSnapshot.Length);
                WpfTextView.Caret.MoveTo (point);
                WpfTextView.DisplayTextLineContainingBufferPosition (point, 0.0, ViewRelativePosition.Bottom);
            }
        }

        private async Task<AnglrPDAViableSet> AnalyzePDAStack (AnglrDebuggerGetPDAStack stack)
        {
            int counter = 0;

            AnglrPDAViableSet list = new AnglrPDAViableSet (Logger);
            try
            {
                AnglrDrawingDictionary dictionary = DictionaryItem?.Drawings;
                if (dictionary == null)
                {
                    Logger?.ErrorLine ($"dictionary = null");
                    return list;
                }

                bool full = false;
                foreach (var cell in stack.PDAStackCells.Reverse ())
                {
                    AnglrGetParserStateItemResult pdaStateItem = await anglrLangService?.InvokeGetParserState (new AnglrGetParserStateItemParams ()
                    {
                        TextDocument = new TextDocumentIdentifier ()
                        {
                            Uri = null
                        },
                        MagicNr = MagicNumber,
                        StateNr = cell.State
                    });
                    if (pdaStateItem == null)
                        continue;
                    AnglrPDASet anglrPDASet = new AnglrPDASet (pdaStateItem, Logger);
                    anglrPDASet.Load (full);
                    list.Add (anglrPDASet);
                    counter += anglrPDASet.Count;
                    full = true;
                }
                Logger?.DebugLine ($"generated {counter} visuals");
                list.Reverse ();
            }
            catch (Exception e)
            {
                Logger?.ErrorLine (e, $"cannot analyze PDA stack");
            }
            return list;
        }

        private void CreateVisuals (AnglrDebuggerGetPDAStack pdaStack)
        {
            return;
            layer.RemoveAllAdornments ();
            IWpfTextViewLineCollection textViewLines = WpfTextView.TextViewLines;
            Logger?.InfoLine ($"*** CREATE VISUALS ***");
            foreach (var cell in pdaStack.PDAStackCells)
            {
                (int lineno, int column) StartSpan = cell.StartSpan;
                (int lineno, int column) EndSpan = cell.EndSpan;
                Logger?.InfoLine ($"\tspan: {StartSpan} - {EndSpan}");
                ITextSnapshot snapshot = TextBuffer.CurrentSnapshot;
                ITextSnapshotLine startSnapshotLine = snapshot.GetLineFromLineNumber (StartSpan.lineno);
                ITextSnapshotLine endSnapshotLine = snapshot.GetLineFromLineNumber (EndSpan.lineno);
                SnapshotPoint startSnapshotPoint = startSnapshotLine.Start + StartSpan.column;
                SnapshotPoint endSnapshotPoint = endSnapshotLine.Start + EndSpan.column;
                SnapshotSpan snapshotSpan = new SnapshotSpan (startSnapshotPoint, endSnapshotPoint);
                Geometry geometry = textViewLines.GetLineMarkerGeometry (snapshotSpan);
                if (geometry == null)
                    continue;
                Rect bounds = geometry.Bounds;
                Logger?.InfoLine ($"\tgeometry bounds: ({bounds.Left}, {bounds.Top}, {bounds.Width}, {bounds.Height})");
                var drawing = new GeometryDrawing (this.brush, this.pen, geometry);
                drawing.Freeze ();

                var drawingImage = new DrawingImage (drawing);
                drawingImage.Freeze ();

                var image = new Image
                {
                    Source = drawingImage,
                };

                // Align the image with the top of the bounds of the text geometry
                Canvas.SetLeft (image, geometry.Bounds.Left);
                Canvas.SetTop (image, geometry.Bounds.Top);

                layer.AddAdornment (AdornmentPositioningBehavior.TextRelative, snapshotSpan, null, image, null);
            }
        }

        public void AddAdornment (AnglrDebuggerGetPDAStackCell cell)
        {
            return;
            RemoveAdornment (cell);
            IWpfTextViewLineCollection textViewLines = WpfTextView.TextViewLines;
            (int lineno, int column) StartSpan = cell.StartSpan;
            (int lineno, int column) EndSpan = cell.EndSpan;
            ITextSnapshot snapshot = TextBuffer.CurrentSnapshot;
            ITextSnapshotLine startSnapshotLine = snapshot.GetLineFromLineNumber (StartSpan.lineno);
            ITextSnapshotLine endSnapshotLine = snapshot.GetLineFromLineNumber (EndSpan.lineno);
            SnapshotPoint startSnapshotPoint = startSnapshotLine.Start + StartSpan.column;
            SnapshotPoint endSnapshotPoint = endSnapshotLine.Start + EndSpan.column;
            SnapshotSpan snapshotSpan = new SnapshotSpan (startSnapshotPoint, endSnapshotPoint);
            Geometry geometry = textViewLines.GetLineMarkerGeometry (snapshotSpan);
            if (geometry == null)
                return;
            var drawing = new GeometryDrawing (this.brush, this.pen, geometry);
            drawing.Freeze ();

            var drawingImage = new DrawingImage (drawing);
            drawingImage.Freeze ();

            var image = new Image
            {
                Source = drawingImage,
            };

            // Align the image with the top of the bounds of the text geometry
            Canvas.SetLeft (image, geometry.Bounds.Left);
            Canvas.SetTop (image, geometry.Bounds.Top);

            layer.AddAdornment (AdornmentPositioningBehavior.TextRelative, snapshotSpan, null, image, null);
            adornmentItems [cell.State] = image;
        }

        public void RemoveAdornment (AnglrDebuggerGetPDAStackCell cell)
        {
            return;
            if (adornmentItems.TryGetValue (cell.State, out var adornment))
            {
                layer.RemoveAdornment (adornment);
                adornmentItems.Remove (cell.State);
            }
        }

        async Task InvokeRpcSessionAsync (int count, Stream pipe, CancellationToken token, object msgFormatter)
        {
            Rpc = JsonRpc.Attach (pipe, pipe, msgFormatter);
            Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: rpc channel {count} created");
            Rpc.Disconnected += Rpc_Disconnected;
            await Rpc.Completion;
            Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: rpc channel {count} completed");
            Rpc.Dispose ();
            Logger?.InfoLine ($"<AnglrDebuggerClientBridge>: rpc channel {count} disposed");
            Rpc = null;
        }

        private void breakButton_Click (object sender, RoutedEventArgs e)
        {
            if (Rpc != null)
                try
                {
                    Logger?.DebugLine ($"Break Button activated");
                    _ = Rpc.NotifyAsync
                    (
                        AnglrDebuggerJsonRpcMessageNames.DbgBreakMessageName,
                        new AnglrDebuggerDbgBreakRequest ()
                    );
                }
                catch (Exception ex)
                {
                    Logger?.ErrorLine (ex, $"Break Button exception");
                }
            else
                Logger?.ErrorLine ($"Break Button: no RPC");
        }

        private void continueButton_Click (object sender, RoutedEventArgs e)
        {
            if (Rpc != null)
                try
                {
                    continueButton.IsEnabled = false;
                    Logger?.DebugLine ($"Continue Button activated");
                    AnglrBreakPointDBChunk chunk = null;
                    if (!AnglrBreakPointDB.Get (MagicNumber, out chunk))
                        chunk = new AnglrBreakPointDBChunk ()
                        {
                            Changed = true
                        };
                    _ = Rpc.InvokeAsync
                    (
                        AnglrDebuggerJsonRpcMessageNames.DbgContinueMessageName,
                        new AnglrDebuggerDbgContinueRequest ()
                        {
                            SequenceNr = 0,
                            BreakPointDB = chunk.Changed ? JsonConvert.SerializeObject (chunk) : null
                        }
                    );
                    chunk.Changed = false;
                }
                catch (Exception ex)
                {
                    Logger?.ErrorLine (ex, $"Continue Button exception");
                }
            else
                Logger?.ErrorLine ($"Continue Button: no RPC");
        }

        private void singleStepButton_Click (object sender, RoutedEventArgs e)
        {
            if (Rpc != null)
                try
                {
                    Logger?.DebugLine ($"Single Step Button activated");
                    AnglrBreakPointDBChunk chunk = null;
                    if (!AnglrBreakPointDB.Get (MagicNumber, out chunk))
                        chunk = new AnglrBreakPointDBChunk ()
                        {
                            Changed = true
                        };
                    _ = Rpc.InvokeAsync
                    (
                        AnglrDebuggerJsonRpcMessageNames.DbgSingleStepMessageName,
                        new AnglrDebuggerDbgSingleStepRequest ()
                        {
                            SequenceNr = 0,
                            BreakPointDB = chunk.Changed ? JsonConvert.SerializeObject (chunk) : null
                        }
                    );
                    chunk.Changed = false;
                }
                catch (Exception ex)
                {
                    Logger?.ErrorLine (ex, $"Single Step exception");
                }
            else
                Logger?.ErrorLine ($"Single Step Button: no RPC");
        }
    }
}
