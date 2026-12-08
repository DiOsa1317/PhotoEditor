# Телеметрия и мониторинг

## Запуск через Docker Compose

Из корня репозитория создай `.env` из примера, только если файла ещё нет, затем собери и запусти стек:

```bash
test -f .env || cp .env.example .env
docker compose up -d --build
docker compose ps
```

Compose запускает WebAPI, Worker, SignalR, MongoDB, RabbitMQ, Elasticsearch, Logstash, Kibana, Prometheus, Jaeger и Grafana. Если порт `5000` занят, укажи в `.env` свободное значение, например `WEBAPI_PORT=5002`. Внутри Docker WebAPI по-прежнему слушает порт `80`; `WEBAPI_PORT` задаёт только порт на компьютере. SignalR-клиент использует ту же настройку.

| Сервис | Адрес |
| --- | --- |
| Swagger WebAPI | `http://localhost:<WEBAPI_PORT>/swagger` (по умолчанию `5000`) |
| SignalR-клиент | `http://localhost:5001` |
| Grafana | `http://localhost:3000` |
| Prometheus | `http://localhost:9090` |
| Jaeger UI | `http://localhost:16687` |
| Kibana | `http://localhost:5601` |
| Elasticsearch | `http://localhost:9201` |
| RabbitMQ Management | `http://localhost:15673` |

Для Grafana начальный логин — `admin`; пароль задаётся `GRAFANA_ADMIN_PASSWORD` в `.env` и по умолчанию равен `admin`. Elasticsearch настроен без встроенной авторизации для локального Compose.

Остановить контейнеры, сохранив данные MongoDB:

```bash
docker compose down
```

## Метрики

Все три приложения публикуют метрики Prometheus на `/metrics`:

- WebAPI: `http://localhost:<WEBAPI_PORT>/metrics`
- Worker: `http://localhost:5209/metrics`
- SignalR: `http://localhost:5001/metrics`

Prometheus опрашивает контейнерные адреса `webapi:80`, `worker:80` и `signalr:80` каждые 5 секунд. Конфигурация находится в `observability/prometheus.yml`.

Основные HTTP-метрики: `http_requests_received_total`, `http_request_duration_seconds` и `http_requests_in_progress`. Также собираются метрики процесса: память, CPU и потоки. Worker публикует метрики из `Shared.Telemetry.TaskMetrics`:

- `tasks_pending_total` — число полученных задач в обработке;
- `tasks_failed_total` — число задач, завершённых ошибкой;
- `tasks_retry_total` — число повторных доставок задач;
- `job_duration_seconds` — длительность обработки задачи;
- `task_wait_duration_seconds` — время ожидания задачи до начала обработки.

Пользовательские метрики Worker появляются после обработки первой задачи. Consumer записывает метрики при получении, повторе, ошибке и завершении обработки задачи. Проверить метрики можно в Prometheus на `http://localhost:9090` или на дашборде Grafana.

## Мониторинг в Kubernetes

Манифест `Deploy/observability.yaml` разворачивает Prometheus и Grafana внутри кластера. Prometheus опрашивает сервисы `webapi`, `worker` и `signalr` по `/metrics`; Grafana автоматически загружает источник Prometheus и дашборд **PixelQueue — metrics**. Эти сервисы используют `ClusterIP`, поэтому они не публикуются в интернет.

Перед применением манифеста создай пароль Grafana в Kubernetes Secret, не добавляя его в репозиторий:

```bash
printf 'Grafana admin password: '
read -s GRAFANA_PASS
printf '\n'
kubectl create secret generic pixelqueue-grafana-secrets \
  --from-literal=admin-password="$GRAFANA_PASS"
unset GRAFANA_PASS
kubectl apply -f Deploy/observability.yaml
kubectl rollout status deployment/prometheus
kubectl rollout status deployment/grafana
```

Пользователь `admin` задаётся манифестом. Для доступа из компьютера, подключённого к кластеру, используй port-forward:

```bash
kubectl port-forward service/grafana 3001:3000
```

Затем открой `http://localhost:3001` и выбери **Dashboards → PixelQueue → PixelQueue — metrics**. Порт `3001` выбран, чтобы не конфликтовать с Grafana из Docker Compose на `3000`. Для удалённого доступа к Grafana администратору кластера нужно предоставить защищённый доступ; Prometheus и Grafana не следует открывать наружу напрямую.

## Проверка состояния

- WebAPI: `GET /health` сообщает, что процесс запущен; `GET /ready` проверяет доступность MongoDB и RabbitMQ.
- Worker: `GET /health` проверяет доступность сервиса; `GET /ready` проверяет MongoDB и RabbitMQ.
- SignalR: `GET /health/live` проверяет, что процесс запущен; `GET /health/ready` проверяет готовность сервиса принимать подключения.

## Логи

WebAPI, Worker и SignalR пишут в stdout логи Serilog в компактном JSON-формате. Если задан `Elasticsearch:Url`, каждый сервис дополнительно отправляет записи напрямую в Elasticsearch через `Elastic.Serilog.Sinks`, в data stream `logs-pixelqueue-local`. В формате Serilog Compact поле `@tr` содержит trace ID, `@sp` — span ID. WebAPI добавляет в логи `CorrelationId` и возвращает заголовок `X-Correlation-Id`; в сообщениях SignalR correlation ID берётся из заголовков MassTransit.

Grafana автоматически получает источник Elasticsearch и показывает свежие записи в дашборде **PixelQueue — overview**. Для просмотра логов в Kibana открой `http://localhost:5601` и создай Data View `logs-pixelqueue-local*` с временным полем `@timestamp`.

В Compose также настроен Logstash на порту `5044`: он принимает Beats и отправляет события в индекс `logstash-*`. Приложения направляют текущий поток логов напрямую в Elasticsearch, минуя Logstash.

## Трассы

Все три сервиса используют OpenTelemetry и отправляют трассы по OTLP в Jaeger. В Docker Compose адрес коллектора — `http://jaeger:4317`, задаётся через `OTEL_EXPORTER_OTLP_ENDPOINT`. В трассировку включены ASP.NET Core, источники MassTransit и MongoDB Driver. Частые запросы `/metrics` и маршруты проверки здоровья исключаются из трасс там, где задан фильтр.

Посмотреть трассы можно двумя способами:

1. В Grafana открой **Dashboards → PixelQueue → PixelQueue — overview**. Таблицы **Recent traces** показывают трассы WebAPI, Worker и SignalR. Нажми Trace ID, чтобы открыть трассу в Jaeger.
2. Открой Jaeger UI на `http://localhost:16687`, выбери сервис и нажми **Find Traces**.

Дашборд использует выбранный сверху диапазон времени (по умолчанию последние 15 минут). Для появления трассы в таблице она должна попадать в этот интервал.

## Проверка полного сценария

1. Открой Swagger WebAPI и выполни `POST /tasks`, загрузив изображение и выбрав фильтр. Для проверки в репозитории есть `tests/UnitTests/sample.jpg`.
2. Скопируй `id` из ответа и проверь статус через `GET /tasks/{id}`. После обработки Worker статус должен стать `Completed`.
3. Обнови дашборд Grafana: HTTP-запросы появятся на графике метрик, новые записи — в панели логов, а трассы — в таблицах соответствующих сервисов.

Для создания задачи из терминала при стандартном `WEBAPI_PORT=5000`:

```bash
curl -X POST http://localhost:5000/tasks \
  -F 'file=@tests/UnitTests/sample.jpg' \
  -F 'filter=Negative' \
  -F 'blurRadius=0'
```

Если в `.env` установлен `WEBAPI_PORT=5002`, укажи в URL `http://localhost:5002/tasks`.
