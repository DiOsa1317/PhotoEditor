# Телеметрия

## Логи
- Библиотека: Serilog, вывод в консоль в формате JSON (CompactJsonFormatter)
- На каждый HTTP-запрос пишется одна строка: метод, путь, код ответа, время (мс)
- Поле `@tr` — traceId (идентификатор трассы OpenTelemetry), `@sp` — spanId. По traceId из лога можно найти трассу в Jaeger
- В каждой строке лога WebApi есть `CorrelationId`: берётся из заголовка `X-Correlation-Id`, а если его нет, создаётся новый. Тот же номер возвращается в ответе в заголовке `X-Correlation-Id`
- В SignalR `CorrelationId` пишется в логах консьюмеров (`CorrelationHelper`): берётся из заголовка сообщения `X-Correlation-Id`, а если его нет, используется `ConversationId`, который MassTransit присваивает цепочке сообщений

## Метрики
- Библиотека: prometheus-net.AspNetCore, адрес `/metrics`
- Метрики и JSON-логи есть у всех трёх сервисов: WebApi (`:5000/metrics`), Worker (`:5209/metrics`), SignalR (`:5001/metrics`)
- Основные метрики:
    - `http_requests_received_total`: сколько запросов обработано (по методу, адресу и коду ответа);
    - `http_request_duration_seconds`: время ответа;
    - `http_requests_in_progress`: сколько запросов обрабатывается сейчас.
- Также автоматически собираются метрики процесса: память, процессор, потоки.
- Свои метрики описаны в `Shared.Telemetry.TaskMetrics`:
    - `tasks_pending_total` (gauge): сколько задач ждёт или обрабатывается;
    - `tasks_failed_total` (counter): сколько задач завершилось ошибкой;
    - `tasks_retry_total` (counter): сколько повторных доставок задач;
    - `job_duration_seconds` (histogram): время обработки задачи, корзины от 0,05 с с удвоением (10 штук);
    - `task_wait_duration_seconds` (histogram): время ожидания задачи перед началом обработки.
- Метрики вызываются в `Worker.Infrastructure.Consumers.TaskCreatedConsumer`: `TaskReceived()`, `TaskWaiting(seconds)`, `TaskCompleted(seconds)`, `TaskFailed()`, `TaskRetry()`, `TaskFaulted()`

## Проверка состояния
- WebApi: `GET /health` (liveness, 200), `GET /ready` (readiness, 200 если MongoDB и RabbitMQ доступны, иначе 503)
- Worker: `GET /health` (200), `GET /ready` (readiness, 200 если MongoDB и RabbitMQ доступны, иначе 503)
- SignalR: `GET /health/live` (процесс жив), `GET /health/ready` (проверяет RabbitMQ, иначе 503)
- Эндпоинты `/metrics` и `/health` не попадают в трассы, чтобы их частый опрос не засорял Jaeger

## События очереди
- `TaskCreated` (TaskId, SessionId, Filter, BlurRadius, SourceFileId): WebApi публикует после создания задачи
- `TaskCompleted` (TaskId, SessionId, ResultFileId): Worker публикует после успешной обработки
- `TaskFailed` (TaskId, SessionId, Error): Worker публикует при ошибке
- SignalR-сервис получает `TaskCompleted` и `TaskFailed` и пересылает их пользователю в группу по sessionId

## Трассировка
- OpenTelemetry, трассы отправляются по OTLP в Jaeger. Подключено во всех трёх сервисах (`webapi`, `worker`, `signalr`)
- В трассы попадают HTTP-запросы, отправка и обработка сообщений MassTransit (`send`, `receive`, `process`) и запросы к MongoDB (источник `MongoDB.Driver`). Текст запросов к базе в трассы не попадает
- Контекст трассы передаётся между сервисами через заголовки сообщений RabbitMQ, поэтому трасса получается сквозной без дополнительного кода
- Адрес сборщика задаётся переменной окружения `OTEL_EXPORTER_OTLP_ENDPOINT` (в docker-compose: `http://jaeger:4317`)
- Локальный запуск Jaeger (уже в docker-compose):
  ```bash
  docker compose up -d jaeger
  ```
  Интерфейс: http://localhost:16686, выбрать сервис `webapi`, нажать Find Traces и открыть трассу `POST /tasks`
