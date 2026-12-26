// 'Custom Code - MY - 2026-12-19 - WO-none
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Data.SqlClient;

namespace WorkLog.Data;

/// <summary>Note types with their ready layouts.</summary>
public static class NoteTypes
{
    public const string None = "(no type)";
    public static readonly string[] All = [None, "Investigation", "Customer reply", "RD", "KB"];

    /// <summary>Starting text of a new, empty note of this type.</summary>
    public static string Template(string? type, string? wo, string? customer) => type switch
    {
        "Investigation" => "Cause: \nProof: \nFix: \nNot verified: ",
        "Customer reply" => "Hi ,\n\nOur development team has finished reviewing this Work Order and has found a solution to the reported problem.\n\n", // 'Custom Code - MY - 2026-12-26 - WO-none: no company name
        "RD" => $"Before I send this issue to RD, do we have a fix for this?\n\nWO: {wo}\nCustomer: {customer}\nProblem: \nSteps to reproduce: \nAlready checked: ",
        "KB" => "KB#: \nProblem: \nCause: \nSolution: ",
        _ => "",
    };
}

/// <summary>A screenshot of a note. Id 0 = pasted but not saved yet.</summary>
public class NoteImage
{
    public int Id { get; set; }
    public string FileName { get; set; } = "";
    public byte[] Data { get; set; } = [];

    public static string Folder => Path.Combine(Db.AppDir, "Screenshots");
    public static string CopyFolder => Path.Combine(Db.AppDir, "Backups", "Screenshots");

    public static byte[]? Read(string fileName)
    {
        var path = new[] { Folder, CopyFolder }.Select(f => Path.Combine(f, fileName)).FirstOrDefault(File.Exists);
        return path == null ? null : File.ReadAllBytes(path);
    }

    public static string Write(byte[] data)
    {
        Directory.CreateDirectory(Folder);
        var name = Guid.NewGuid().ToString("N") + (data[0] == 0x89 ? ".png" : ".jpg");
        File.WriteAllBytes(Path.Combine(Folder, name), data);
        return name;
    }

    public static void Remove(IEnumerable<string> fileNames)
    {
        foreach (var name in fileNames)
            try { File.Delete(Path.Combine(Folder, name)); } catch (IOException) { }
    }

    public static void CopyToBackups()
    {
        if (!Directory.Exists(Folder)) return;
        Directory.CreateDirectory(CopyFolder);
        foreach (var file in Directory.GetFiles(Folder))
        {
            var copy = Path.Combine(CopyFolder, Path.GetFileName(file));
            if (!File.Exists(copy)) File.Copy(file, copy);
        }
    }

    public BitmapSource Thumbnail => Decode(Data, 80);
    public BitmapSource Full => Decode(Data, 0);

    static BitmapSource Decode(byte[] data, int height)
    {
        var b = new BitmapImage();
        b.BeginInit();
        b.CacheOption = BitmapCacheOption.OnLoad;
        if (height > 0) b.DecodePixelHeight = height; // a thumbnail takes little memory
        b.StreamSource = new MemoryStream(data);
        b.EndInit();
        b.Freeze();
        return b;
    }

    /// <summary>Screenshot to bytes: at most 1920 wide, PNG or JPEG, whichever is smaller.</summary>
    public static byte[] Encode(BitmapSource source)
    {
        // drop the alpha channel: some clipboard screenshots come fully transparent
        BitmapSource img = new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0);
        if (img.PixelWidth > 1920)
        {
            var k = 1920.0 / img.PixelWidth;
            img = new TransformedBitmap(img, new ScaleTransform(k, k));
        }
        var png = Save(new PngBitmapEncoder(), img);
        var jpg = Save(new JpegBitmapEncoder { QualityLevel = 85 }, img);
        return png.Length <= jpg.Length ? png : jpg;
    }

    static byte[] Save(BitmapEncoder encoder, BitmapSource img)
    {
        encoder.Frames.Add(BitmapFrame.Create(img));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }
}

public static partial class Repo
{
    public static List<NoteImage> Images(int noteId) =>
        Query(r => new NoteImage { Id = (int)r["Id"], FileName = (string)r["FileName"] },
              "SELECT Id, FileName FROM dbo.NoteImage WHERE NoteId = @n ORDER BY Id", ("@n", noteId))
            .Where(i => (i.Data = NoteImage.Read(i.FileName) ?? []).Length > 0).ToList();

    public static Dictionary<int, int> ImageCounts(int queueItemId) =>
        Query(r => ((int)r["NoteId"], (int)r["Cnt"]), """
            SELECT i.NoteId, COUNT(*) AS Cnt FROM dbo.NoteImage i JOIN dbo.Note n ON n.Id = i.NoteId
            WHERE n.QueueItemId = @q GROUP BY i.NoteId
            """, ("@q", queueItemId)).ToDictionary(x => x.Item1, x => x.Item2);

    public static int InsertImage(int noteId, byte[] data) => Convert.ToInt32(Scalar(
        "INSERT dbo.NoteImage (NoteId, FileName) OUTPUT inserted.Id VALUES (@n, @f)", ("@n", noteId), ("@f", NoteImage.Write(data))));

    static void DeleteImages(string where, int id) => NoteImage.Remove(
        Query(r => (string)r["FileName"], "DELETE dbo.NoteImage OUTPUT deleted.FileName WHERE " + where, ("@id", id)));

    public static void DeleteImage(int id) => DeleteImages("Id = @id", id);
}
// '-- End Custom Code
