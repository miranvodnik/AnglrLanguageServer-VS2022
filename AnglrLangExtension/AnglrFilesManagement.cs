
using EnvDTE;
using EnvDTE80;
using Microsoft.VisualStudio.LanguageServer.Client;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Utilities;
using System;
using System.ComponentModel.Composition;
using System.IO;
using System.Threading.Tasks;

namespace AnglrLangExtension
{
    public static class AnglrExtensions
    {

        public static string GetFileName (this ITextBuffer buffer)
        {
            ThreadHelper.ThrowIfNotOnUIThread ();
            if (buffer == null)
                return null;

            IVsTextBuffer bufferAdapter;
            buffer.Properties.TryGetProperty (typeof (IVsTextBuffer), out bufferAdapter);
            if (bufferAdapter == null)
                return null;

            var persistFileFormat = bufferAdapter as IPersistFileFormat;
            string ppzsFilename = null;
            if (persistFileFormat != null)
                persistFileFormat.GetCurFile (out ppzsFilename, out _);

            return ppzsFilename;
        }
    }

    public static class AnglrContentDefinition
    {
        public const string AnglrContentTypeDefinitionName = "anglr";
        public const string AnglrFileExtensionDefinitionName = ".anglr";
        public const string AnglrDbgContentTypeDefinitionName = "anglr-dbg";
        public const string AnglrDbgFileExtensionDefinitionName = ".anglrdbg";
        public const string PdaCellAdornmentLayerName = "PdaCellAdornmentLayer";

        [Export]
        [Name (AnglrContentTypeDefinitionName)]
        [BaseDefinition (CodeRemoteContentDefinition.CodeRemoteContentTypeName)]
        public static ContentTypeDefinition AnglrContentTypeDefinition;

        [Export]
        [FileExtension (AnglrFileExtensionDefinitionName)]
        [ContentType (AnglrContentTypeDefinitionName)]
        public static FileExtensionToContentTypeDefinition AnglrFileExtensionDefinition;

        [Export]
        [Name (AnglrDbgContentTypeDefinitionName)]
        [BaseDefinition (CodeRemoteContentDefinition.CodeRemoteContentTypeName)]
        [TextViewRole (PredefinedTextViewRoles.Document)]
        [TextViewRole (PredefinedTextViewRoles.Editable)]
        public static ContentTypeDefinition AnglrDbgContentTypeDefinition;

        [Export]
        [FileExtension (AnglrDbgFileExtensionDefinitionName)]
        [ContentType (AnglrDbgContentTypeDefinitionName)]
        public static FileExtensionToContentTypeDefinition AnglrDbgFileExtensionDefinition;

        [Export (typeof (AdornmentLayerDefinition))]
        [Name (PdaCellAdornmentLayerName)]
        [Order (After = PredefinedAdornmentLayers.Selection, Before = PredefinedAdornmentLayers.Text)]
        public static AdornmentLayerDefinition pdaCellAdornmentLayer;
    }

    [Export (typeof (IWpfTextViewCreationListener))]
    [ContentType (AnglrContentDefinition.AnglrDbgContentTypeDefinitionName)]
    [TextViewRole (PredefinedTextViewRoles.Document)]
    internal sealed class AnglrDbgDocumentViewListener
        : IWpfTextViewCreationListener
    {
        private static DTE2 dTE = null;
        public delegate void OnDocumentCreated (IWpfTextView textView);
        public static event OnDocumentCreated onDocumentCreated;
        public static async Task<string> RegisterNewFileNameAsync (string fileName)
        {
            if ((dTE == null) &&
                ((dTE = Package.GetGlobalService (typeof (DTE)) as DTE2) == null))
                return null;

            string dbgFileName = $"{System.IO.Path.GetFileNameWithoutExtension (fileName)}{AnglrContentDefinition.AnglrDbgFileExtensionDefinitionName}";

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync ();

            return (dTE.ItemOperations.NewFile (@"General\Text File", dbgFileName, EnvDTE.Constants.vsViewKindTextView) != null) ? dbgFileName : null;
        }
        public void TextViewCreated (IWpfTextView textView)
        {
            onDocumentCreated?.Invoke (textView);
        }
    }
}
