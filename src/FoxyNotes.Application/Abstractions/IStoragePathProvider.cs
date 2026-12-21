namespace FoxyNotes.Application.Abstractions;

public interface IStoragePathProvider
{
    string DataRootDirectory { get; }
    string DatabaseFilePath { get; }
    string AttachmentsDirectory { get; }
    string BackupsDirectory { get; }
    long CalculateLocalStorageBytes();
}
