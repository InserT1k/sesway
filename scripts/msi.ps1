# Small Windows Installer API wrapper (msi.dll) shared by build-msi.ps1 and the installer tests.
# The COM automation objects have no type library for PowerShell, so this uses the C API instead.
if (-not ('SeswayMsi' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class SeswayMsi {
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiOpenDatabaseW(string path, IntPtr persist, out IntPtr handle);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiDatabaseGenerateTransformW(IntPtr db, IntPtr reference, string file, int r1, int r2);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiCreateTransformSummaryInfoW(IntPtr db, IntPtr reference, string file, int errors, int validation);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiDatabaseOpenViewW(IntPtr db, string query, out IntPtr view);
    [DllImport("msi.dll")] static extern uint MsiViewExecute(IntPtr view, IntPtr record);
    [DllImport("msi.dll")] static extern uint MsiViewFetch(IntPtr view, out IntPtr record);
    [DllImport("msi.dll")] static extern IntPtr MsiCreateRecord(uint fields);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiRecordSetStringW(IntPtr record, uint field, string value);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiRecordSetStreamW(IntPtr record, uint field, string path);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiRecordGetStringW(IntPtr record, uint field, StringBuilder value, ref uint length);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiGetSummaryInformationW(IntPtr db, string path, uint updates, out IntPtr info);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiSummaryInfoGetPropertyW(IntPtr info, uint property, out uint type, out int number, IntPtr time, StringBuilder value, ref uint length);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiSummaryInfoSetPropertyW(IntPtr info, uint property, uint type, int number, IntPtr time, string value);
    [DllImport("msi.dll")] static extern uint MsiSummaryInfoPersist(IntPtr info);
    [DllImport("msi.dll")] static extern uint MsiDatabaseCommit(IntPtr db);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern uint MsiGetProductInfoW(string product, string property, StringBuilder value, ref uint length);
    [DllImport("msi.dll")] static extern uint MsiCloseHandle(IntPtr handle);

    static void Check(uint code, string what) { if (code != 0) throw new InvalidOperationException(what + " failed with Windows Installer error " + code + "."); }

    static IntPtr Open(string path, bool write) {
        IntPtr db; Check(MsiOpenDatabaseW(path, (IntPtr)(write ? 1 : 0), out db), "Opening " + path); return db;
    }

    // Saves the difference between two packages as a transform that can be applied without checks.
    public static void CreateTransform(string basePath, string targetPath, string transformPath) {
        IntPtr reference = Open(basePath, false), target = Open(targetPath, false);
        try {
            Check(MsiDatabaseGenerateTransformW(target, reference, transformPath, 0, 0), "Generating the transform");
            Check(MsiCreateTransformSummaryInfoW(target, reference, transformPath, 0, 0), "Writing the transform summary");
        } finally { MsiCloseHandle(target); MsiCloseHandle(reference); }
    }

    // Stores a transform inside the package and lists its language in the summary Template.
    public static void EmbedLanguageTransform(string packagePath, string transformPath, string language, string expectedTemplate, string template) {
        IntPtr db = Open(packagePath, true);
        try {
            IntPtr view, record = MsiCreateRecord(2);
            Check(MsiDatabaseOpenViewW(db, "INSERT INTO `_Storages` (`Name`, `Data`) VALUES (?, ?)", out view), "Opening _Storages");
            try {
                Check(MsiRecordSetStringW(record, 1, language), "Naming the storage");
                Check(MsiRecordSetStreamW(record, 2, transformPath), "Reading the transform");
                Check(MsiViewExecute(view, record), "Embedding the transform");
            } finally { MsiCloseHandle(record); MsiCloseHandle(view); }
            IntPtr info;
            Check(MsiGetSummaryInformationW(db, null, 1, out info), "Opening the summary");
            try {
                uint type, length = 256; int number; var current = new StringBuilder((int)length);
                Check(MsiSummaryInfoGetPropertyW(info, 7, out type, out number, IntPtr.Zero, current, ref length), "Reading the template");
                if (current.ToString() != expectedTemplate) throw new InvalidOperationException("Unexpected package template " + current + ".");
                Check(MsiSummaryInfoSetPropertyW(info, 7, 30, 0, IntPtr.Zero, template), "Writing the template");
                Check(MsiSummaryInfoPersist(info), "Saving the summary");
            } finally { MsiCloseHandle(info); }
            Check(MsiDatabaseCommit(db), "Saving the package");
        } finally { MsiCloseHandle(db); }
    }

    // First column of the first row, or null.
    public static string Query(string packagePath, string query) {
        IntPtr db = Open(packagePath, false), view = IntPtr.Zero, record = IntPtr.Zero;
        try {
            Check(MsiDatabaseOpenViewW(db, query, out view), "Query");
            Check(MsiViewExecute(view, IntPtr.Zero), "Query");
            if (MsiViewFetch(view, out record) != 0) return null;
            uint length = 1024; var value = new StringBuilder((int)length);
            Check(MsiRecordGetStringW(record, 1, value, ref length), "Reading a value");
            return value.ToString();
        } finally { MsiCloseHandle(record); MsiCloseHandle(view); MsiCloseHandle(db); }
    }

    public static string ProductInfo(string productCode, string property) {
        uint length = 256; var value = new StringBuilder((int)length);
        Check(MsiGetProductInfoW(productCode, property, value, ref length), "Reading product " + property);
        return value.ToString();
    }
}
'@
}
