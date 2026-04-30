using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Core.Model
{
    public class HashedPassword
    {
        [BsonId]
        [BsonRepresentation(BsonType.String)]
        public Guid Id { get; set; }

        [BsonElement("hash")]
        public string Hash { get; set; } = string.Empty;

        [BsonElement("passwords")]
        [BsonIgnoreIfNull]
        public string[]? Passwords { get; set; }

        [BsonElement("workerCompleted")]
        public int[] WorkerCompleted { get; set; } = Array.Empty<int>();

        [BsonElement("createdAt")]
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

        [BsonElement("maxLength")]
        public int MaxLength { get; set; }

        public HashedPassword() { }

        public HashedPassword(string hash, int workerCount, int maxLength = 5)
        {
            Id = Guid.NewGuid();
            Hash = hash;
            MaxLength = maxLength;
            WorkerCompleted = new int[workerCount];
            Passwords = null;
        }
    }
}
//namespace Core.Model
//{
//    public class HashedPassword
//    {
//        public string Hash { get; set; }
//        public string[]? Passwords { get; set; }
//        public int[] WorkerCompleted { get; set; }

//        public HashedPassword(string hash, int workerCount)
//        {
//            Hash = hash;
//            WorkerCompleted = new int[workerCount];
//            Passwords = null;
//        }
//    }
//}

