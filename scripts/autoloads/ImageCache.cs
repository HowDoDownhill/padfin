using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace Padfin;

/// <summary>Artwork loader with a memory LRU and a disk cache under user://cache/img.</summary>
public partial class ImageCache : Node
{
    private const int MemoryLimit = 300;
    // A full backdrop takes about 8 MB, far more than a poster, so the total size has a limit too.
    private const long MemoryByteLimit = 512L * 1_048_576;
    // Waits between tries for a picture the server could not deliver: about eight minutes in all.
    private static readonly int[] RetrySeconds = { 2, 5, 10, 20, 30, 60, 120, 240 };

    public static ImageCache I { get; private set; }

    private readonly Dictionary<string, LinkedListNode<(string Url, ImageTexture Texture)>> _memory = new();
    private readonly LinkedList<(string Url, ImageTexture Texture)> _order = new();
    private readonly Dictionary<string, Task<ImageTexture>> _pending = new();
    private readonly SemaphoreSlim _downloads = new(6);
    // Pictures the server could not deliver for now, such as during a dropped connection.
    private readonly HashSet<string> _unreachable = new();
    private string _dir;
    private long _memoryBytes;

    public override void _EnterTree()
    {
        I = this;
        _dir = Path.Combine(OS.GetUserDataDir(), "cache", "img");
        Directory.CreateDirectory(_dir);
    }

    /// <summary>Bytes of artwork saved on disk.</summary>
    public long DiskBytes()
    {
        try { return new DirectoryInfo(_dir).EnumerateFiles().Sum(f => f.Length); }
        catch (IOException) { return 0; }
    }

    /// <summary>Deletes saved artwork. It downloads again as pages need it.</summary>
    public void Clear()
    {
        _memory.Clear();
        _order.Clear();
        _memoryBytes = 0;
        foreach (var file in Directory.EnumerateFiles(_dir))
        {
            try { File.Delete(file); } catch (IOException) { }
        }
    }

    /// <summary>Returns the texture for a URL, or null when it cannot be loaded. Call from the main thread.</summary>
    public Task<ImageTexture> GetAsync(string url)
    {
        if (string.IsNullOrEmpty(url)) { return Task.FromResult<ImageTexture>(null); }
        if (_memory.TryGetValue(url, out var node))
        {
            _order.Remove(node);
            _order.AddFirst(node);
            return Task.FromResult(node.Value.Texture);
        }
        if (_pending.TryGetValue(url, out var pending)) { return pending; }
        var task = LoadAsync(url);
        _pending[url] = task;
        return task;
    }

    /// <summary>
    /// Like GetAsync, and keeps asking for a while when the server cannot be reached. Stops early
    /// once the picture is no longer wanted. A picture the server does not have is not asked for again.
    /// </summary>
    public async Task<ImageTexture> GetPatientlyAsync(string url, Func<bool> wanted)
    {
        var texture = await GetAsync(url);
        for (var i = 0; texture == null && url != null && i < RetrySeconds.Length && _unreachable.Contains(url); i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(RetrySeconds[i]));
            if (!wanted()) { return null; }
            texture = await GetAsync(url);
        }
        return texture;
    }

    private async Task<ImageTexture> LoadAsync(string url)
    {
        ImageTexture texture = null;
        _unreachable.Remove(url);
        try
        {
            var image = await Task.Run(() => FetchAsync(url));
            if (image != null) { texture = ImageTexture.CreateFromImage(image); }
        }
        catch (Exception e)
        {
            if (e is System.Net.Http.HttpRequestException or TaskCanceledException or IOException) { _unreachable.Add(url); }
            GD.Print("Image failed: ", e.Message);
        }
        _pending.Remove(url);
        if (texture != null)
        {
            _memory[url] = _order.AddFirst((url, texture));
            _memoryBytes += BytesOf(texture);
            while (_order.Count > MemoryLimit || (_memoryBytes > MemoryByteLimit && _order.Count > 1))
            {
                _memoryBytes -= BytesOf(_order.Last.Value.Texture);
                _memory.Remove(_order.Last.Value.Url);
                _order.RemoveLast();
            }
        }
        return texture;
    }

    private static long BytesOf(ImageTexture texture) => 4L * texture.GetWidth() * texture.GetHeight();

    /// <summary>
    /// Loads an image without keeping it in memory or on disk. For large sheets such as scrubbing
    /// thumbnails, which the caller holds only while it needs them.
    /// </summary>
    public async Task<ImageTexture> LoadUncachedAsync(string url)
    {
        try
        {
            var image = await Task.Run(() => FetchAsync(url, false));
            return image != null ? ImageTexture.CreateFromImage(image) : null;
        }
        catch (Exception e)
        {
            GD.Print("Image failed: ", e.Message);
            return null;
        }
    }

    private async Task<Image> FetchAsync(string url, bool useDisk = true)
    {
        var file = Path.Combine(_dir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(url))));
        byte[] bytes = null;
        if (useDisk && File.Exists(file))
        {
            try { bytes = await File.ReadAllBytesAsync(file); } catch (IOException) { }
        }
        if (bytes != null)
        {
            var saved = Decode(bytes);
            if (saved != null) { return saved; }
            // A damaged file, such as one cut short by a crash. It is downloaded again.
            try { File.Delete(file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        await _downloads.WaitAsync();
        try
        {
            using var request = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, url);
            // Artwork also comes from Seerr and TMDB. The Jellyfin token goes only to the Jellyfin server.
            if (Jellyfin.I.Server != "" && url.StartsWith(Jellyfin.I.Server + "/"))
            {
                request.Headers.TryAddWithoutValidation("Authorization", Jellyfin.I.AuthHeader);
            }
            using var response = await Jellyfin.I.Http.SendAsync(request);
            // A busy or restarting server is worth asking again. Any other refusal is final.
            if ((int)response.StatusCode is >= 500 or 408 or 429)
            {
                throw new System.Net.Http.HttpRequestException($"the server answered {(int)response.StatusCode}");
            }
            if (!response.IsSuccessStatusCode) { return null; }
            bytes = await response.Content.ReadAsByteArrayAsync();
        }
        finally { _downloads.Release(); }

        var image = Decode(bytes);
        if (image != null && useDisk) { await SaveAsync(file, bytes); }
        return image;
    }

    /// <summary>Writes beside the file and renames, so a crash never leaves half a picture under the real name.</summary>
    private static async Task SaveAsync(string file, byte[] bytes)
    {
        var part = $"{file}.{Guid.NewGuid():N}.part";
        try
        {
            await File.WriteAllBytesAsync(part, bytes);
            File.Move(part, file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(part); } catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { }
        }
    }

    private static Image Decode(byte[] bytes)
    {
        if (bytes == null || bytes.Length < 12) { return null; }
        var image = new Image();
        Error error;
        if (bytes[0] == 0xFF && bytes[1] == 0xD8) { error = image.LoadJpgFromBuffer(bytes); }
        else if (bytes[0] == 0x89 && bytes[1] == 0x50) { error = image.LoadPngFromBuffer(bytes); }
        else if (bytes[0] == 'R' && bytes[8] == 'W') { error = image.LoadWebpFromBuffer(bytes); }
        else { return null; }
        return error == Error.Ok ? image : null;
    }
}
