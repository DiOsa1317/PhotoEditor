# Разбор сообщений из очередей ошибок (Worker)

Когда сообщение не удалось обработать, оно попадает в одну из очередей ниже.
Задача при этом помечается `Failed` в MongoDB (через `TaskCreatedFaultConsumer`),
а клиенту уходит событие `TaskFailed`.

| Очередь | Что это | Когда появляется |
|---|---|---|
| `_error` | MassTransit error-queue (`ConfigureDefaultErrorTransport`) | после исчерпания ретраев (`Worker:RetryCount`) — временные/неожиданные ошибки |
| `pixelqueue.tasks.dlq` | broker DLQ (DLX `pixelqueue.tasks.dlx`) | сообщение отклонено/истекло на уровне RabbitMQ |

## Как посмотреть

- UI: http://localhost:15672 → Queues → `_error` → Get messages.
- CLI:

```bash
curl -s -u guest:guest localhost:15672/api/queues/%2F/_error | python3 -m json.tool
```

Смотри поля `properties.headers.x-death` (сколько раз и почему сообщение
dead-letter'илось) и `payload` (тело `TaskCreated`: `taskId`, `sessionId`).

## Как переиграть

1. Убедись, что причина устранена (например, восстановлен исходный файл в GridFS
   или исправлен код обработчика).
2. Пометь задачу в MongoDB обратно в `Pending` и обнули ошибку:

```bash
docker exec -it pixelqueue-mongo mongosh pixelqueue --eval \
 'db.tasks.updateOne({_id:"<taskId>"},{$set:{Status:0,Error:null,LeaseOwner:"",LeaseUntil:new Date(0)}})'
```

3. Верни сообщение в работу: в RabbitMQ Management UI у очереди `task-created_error`
   открой сообщение → Move messages → target queue `task-created`.
   Либо просто создай задачу заново через `POST /tasks`.
