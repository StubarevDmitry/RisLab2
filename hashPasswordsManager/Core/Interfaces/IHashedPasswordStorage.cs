using Core.Model;

namespace Core.Interfaces
{
    public interface IHashedPasswordStorage
    {
        (string, bool) CreateNew(string hash, int workerCount);
        HashedPassword? GetHashedPassword(string id);

        List<int> GetIncompleteParts(HashedPassword record);
        List<HashedPassword> GetIncompleteRecords();
        void SetWorkerCompleted(string id, int partNumber, string[]? passwords, int taskStatus);
        bool AllWorkersCompleted(string id);
        bool IsPartiallyCompleted(string requestId);
    }
}
