#!/bin/bash
set -e

echo "⏳ Waiting for MongoDB Primary to be ready..."
until mongosh --host mongo-primary:27017 --eval "db.adminCommand('ping')" > /dev/null 2>&1; do
  sleep 2
done

echo "✅ Primary is up. Checking if Replica Set is already initialized..."

# Проверяем, не инициализирован ли уже сет (например, при перезапуске с сохранением томов)
IS_INIT=$(mongosh --host mongo-primary:27017 --quiet --eval "try { rs.status().ok } catch(e) { 0 }")

if [ "$IS_INIT" == "1" ]; then
    echo "ℹ️ Replica Set is already initialized."
else
    echo "🚀 Initializing Replica Set..."
    mongosh --host mongo-primary:27017 --eval '
      rs.initiate({
        _id: "rs0",
        members: [
          { _id: 0, host: "mongo-primary:27017", priority: 2 },
          { _id: 1, host: "mongo-sec1:27017", priority: 1 },
          { _id: 2, host: "mongo-sec2:27017", priority: 1 }
        ]
      });
    '
    echo "✅ Replica Set initiated. Waiting for election..."
    # Ждем 10 секунд, чтобы прошли выборы Primary и синхронизация
    sleep 10
fi

echo "🏁 Init script finished."