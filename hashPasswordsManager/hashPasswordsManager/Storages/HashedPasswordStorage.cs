using System;
using System.Collections.Generic;
using System.Linq;
using Core.Interfaces;
using Core.Model;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace hashPasswordsManager.Storages
{
    public class MongoHashedPasswordStorage : IHashedPasswordStorage
    {
        private readonly IMongoCollection<HashedPassword> _collection;
        private readonly ILogger<MongoHashedPasswordStorage> _logger;
        private readonly int _maxStorageSize = 1000;

        public MongoHashedPasswordStorage(
            IMongoClient mongoClient,
            ILogger<MongoHashedPasswordStorage> logger,
            string databaseName = "HashManagerDb",
            string collectionName = "HashedPasswords")
        {
            var database = mongoClient.GetDatabase(databaseName);

            _collection = database.GetCollection<HashedPassword>(collectionName)
                .WithWriteConcern(WriteConcern.WMajority);

            _logger = logger;

            var indexModel = new CreateIndexModel<HashedPassword>(
                Builders<HashedPassword>.IndexKeys.Ascending(x => x.Hash),
                new CreateIndexOptions { Unique = true });
            _collection.Indexes.CreateOne(indexModel);
        }

        public (string, bool) CreateNew(string hash, int workerCount)
        {
            try
            {
                var existing = _collection.Find(x => x.Hash == hash).FirstOrDefault();
                if (existing != null)
                {
                    return (existing.Id.ToString(), false);
                }

                var count = _collection.CountDocuments(FilterDefinition<HashedPassword>.Empty);
                if (count >= _maxStorageSize)
                {
                    var oldest = _collection.Find(FilterDefinition<HashedPassword>.Empty)
                        .SortBy(x => x.CreatedAt)
                        .Limit(1)
                        .FirstOrDefault();
                    if (oldest != null)
                    {
                        _collection.DeleteOne(x => x.Id == oldest.Id);
                    }
                }

                var newEntry = new HashedPassword(hash, workerCount);
                _collection.InsertOne(newEntry);

                _logger.LogDebug($"Создана новая запись с id: {newEntry.Id}");
                return (newEntry.Id.ToString(), true);
            }
            catch (MongoWriteException ex) when (ex.WriteError.Category == ServerErrorCategory.DuplicateKey)
            {

                var existing = _collection.Find(x => x.Hash == hash).FirstOrDefault();
                return (existing?.Id.ToString() ?? Guid.NewGuid().ToString(), false);
            }
        }

        public HashedPassword? GetHashedPassword(string id)
        {
            if (!Guid.TryParse(id, out var guid))
            {
                _logger.LogWarning($"Некорректный формат id: {id}");
                return null;
            }
            return _collection.Find(x => x.Id == guid).FirstOrDefault();
        }

        public void SetWorkerCompleted(string id, int partNumber, string[]? passwords, int taskStatus)
        {
            if (!Guid.TryParse(id, out var guid))
            {
                _logger.LogWarning($"Некорректный формат id: {id}");
                return;
            }

            var filter = Builders<HashedPassword>.Filter.Eq(x => x.Id, guid);
            var update = Builders<HashedPassword>.Update.Set($"WorkerCompleted.{partNumber}", taskStatus);

            if (passwords != null && passwords.Length > 0)
            {
                update = update.PushEach("Passwords", passwords);
            }

            _collection.UpdateOne(filter, update);
            _logger.LogDebug($"Обновлен статус воркера {partNumber} для id {id}");
        }

        public bool AllWorkersCompleted(string id)
        {
            if (!Guid.TryParse(id, out var guid))
            {
                _logger.LogWarning($"Некорректный формат id: {id}");
                return false;
            }
            var doc = _collection.Find(x => x.Id == guid).FirstOrDefault();
            return doc?.WorkerCompleted?.All(c => c == 1) == true;
        }
        public bool IsPartiallyCompleted(string id)
        {
            if (!Guid.TryParse(id, out var guid))
            {
                _logger.LogWarning($"Некорректный формат id: {id}");
                return false;
            }
            var doc = _collection.Find(x => x.Id == guid).FirstOrDefault();
            return doc?.WorkerCompleted?.Any(c => c == 2) == true;
        }

        public int GetCurrentStorageSize()
        {
            return (int)_collection.CountDocuments(FilterDefinition<HashedPassword>.Empty);
        }

        public List<(Guid id, HashedPassword password)> GetAllRecords()
        {
            var docs = _collection.Find(FilterDefinition<HashedPassword>.Empty).ToList();
            return docs.Select(d => (d.Id, d)).ToList();
        }


        public List<HashedPassword> GetIncompleteRecords()
        {
            try
            {
                var filter = Builders<HashedPassword>.Filter.Or(
                    Builders<HashedPassword>.Filter.AnyEq(x => x.WorkerCompleted, 0),
                    Builders<HashedPassword>.Filter.AnyEq(x => x.WorkerCompleted, 2) 
                );

                return _collection.Find(filter).ToList();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ошибка при получении незавершённых записей");
                return new List<HashedPassword>();
            }
        }

        public List<int> GetIncompleteParts(HashedPassword record)
        {
            var incomplete = new List<int>();
            for (int i = 0; i < record.WorkerCompleted.Length; i++)
            {
                if (record.WorkerCompleted[i] != 1)
                {
                    incomplete.Add(i);
                }
            }
            return incomplete;
        }
    }
}