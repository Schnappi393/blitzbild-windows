namespace Blitzbild.Core.Files;

public interface IRecycleBinService
{
    void MoveToRecycleBin(string filePath);
}
