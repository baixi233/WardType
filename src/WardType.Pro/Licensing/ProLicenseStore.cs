namespace WardType.Pro.Licensing;

internal sealed class ProLicenseStore
{
    private readonly string _path;
    private readonly OfflineLicenseVerifier? _verifier;

    internal ProLicenseStore(string dataDirectory, OfflineLicenseVerifier? verifier)
    {
        _path = Path.Combine(dataDirectory, "license.lic");
        _verifier = verifier;
        Current = Load();
    }

    internal LicenseResult Current { get; private set; }

    private LicenseResult Load()
    {
        if (_verifier == null)
            return new(LicenseStatus.Unconfigured);

        try
        {
            using var stream = File.OpenRead(_path);
            if (stream.Length > OfflineLicenseVerifier.MaxKeyLength)
                return new(LicenseStatus.Invalid);
            using var reader = new StreamReader(stream);
            return _verifier.Verify(reader.ReadToEnd().Trim());
        }
        catch (FileNotFoundException) { return new(LicenseStatus.Inactive); }
        catch (DirectoryNotFoundException) { return new(LicenseStatus.Inactive); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(LicenseStatus.StorageError);
        }
    }

    internal LicenseResult Activate(string key)
    {
        key = key.Trim();
        var result = _verifier?.Verify(key) ?? new(LicenseStatus.Unconfigured);
        if (result.Status != LicenseStatus.Valid)
            return result;

        string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(temporary, key);
            File.Move(temporary, _path, overwrite: true);
            return Current = result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(LicenseStatus.StorageError);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    internal LicenseResult Deactivate()
    {
        try
        {
            if (Directory.Exists(Path.GetDirectoryName(_path)))
                File.Delete(_path);
            return Current = new(_verifier == null ? LicenseStatus.Unconfigured : LicenseStatus.Inactive);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new(LicenseStatus.StorageError);
        }
    }
}
