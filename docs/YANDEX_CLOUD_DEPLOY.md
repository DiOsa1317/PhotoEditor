# Развёртывание PixelQueue на Яндекс Облаке

Быстрый запуск всего стека через Docker Compose на одной VM в Yandex Cloud.

## Предварительные требования

- Доступ к [консоли Yandex Cloud](https://console.cloud.yandex.ru/)
- SSH-ключ для подключения к VM
- Приблизительно 4 vCPU, 8 GB RAM, 50 GB диска

---

## Шаг 1: Создать VM в Yandex Cloud

### Через консоль YC

1. Перейдите в [консоль Yandex Cloud](https://console.cloud.yandex.ru/)
2. Создайте новую виртуальную машину:
   - **Имя:** `pixelqueue-vm`
   - **Зона доступности:** `ru-central1-a`
   - **Образ:** `Ubuntu 22.04 LTS`
   - **Платформа:** Intel Ice Lake
   - **vCPU:** 4
   - **Память:** 8 ГБ
   - **Диск:** 50 ГБ (network-ssd)
   - **Сеть:** с публичным IP (автоматически выделяется)
   - **SSH-ключ:** ваш публичный ключ
3. Запишите **публичный IP** виртуальной машины — он понадобится для доступа к сервисам.

### Через YC CLI (альтернатива)

```bash
yc compute instance create \
  --name pixelqueue-vm \
  --zone ru-central1-a \
  --network-interface subnet-name=default-ru-central1-a,nat-ip-version=ipv4 \
  --create-boot-disk image-folder-id=standard-images,image-family=ubuntu-22-04-lts,size=50 \
  --cores=4 --memory=8 \
  --ssh-key ~/.ssh/id_rsa.pub
```

---

## Шаг 2: Открыть порты в Security Groups

В консоли Yandex Cloud найдите группу безопасности VM и откройте следующие порты:

| Порт | Сервис | Назначение |
|------|--------|------------|
| 22 | SSH | Подключение к VM |
| 5000 | WebApi | REST API |
| 5001 | SignalR | Веб-клиент и уведомления |
| 5209 | Worker | Метрики воркера |
| 3000 | Grafana | Дашборды и алерты |
| 16686 | Jaeger | Трассировка запросов |
| 9090 | Prometheus | Метрики |
| 27017 | MongoDB | База данных (опционально) |
| 5672 | RabbitMQ | Очередь задач (опционально) |
| 15672 | RabbitMQ UI | Управление очередью (опционально) |

---

## Шаг 3: Подготовить VM

Подключитесь по SSH и установите Docker:

```bash
ssh <пользователь>@<публичный-IP-VM>

# Установить Docker
sudo apt update && sudo apt install -y docker.io docker-compose-plugin
sudo usermod -aG docker $USER
newgrp docker

# Проверить установку
docker --version
docker compose version
```

### Клонировать репозиторий

```bash
git clone https://github.com/DiOsa1317/PhotoEditor.git
cd PhotoEditor/PhotoEditor
git checkout integration/sprint4
```

---

## Шаг 4: Запустить Docker Compose

```bash
# Создать файл окружения из шаблона
cp .env.example .env

# (Опционально) отредактировать .env, если нужны другие порты
nano .env

# Собрать и запустить все сервисы
docker compose up -d --build

# Проверить статус всех контейнеров
docker compose ps
```

Все 11 сервисов должны быть в статусе `Up`/`Healthy`:

| Сервис | Порт | Назначение |
|--------|------|------------|
| webapi | 5000 | REST API |
| signalr | 5001 | Веб-клиент, SignalR |
| worker | 5209 | Фоновая обработка, метрики |
| mongodb | 27017 | База данных |
| rabbitmq | 5672/15672 | Очередь задач, UI |
| jaeger | 16686 | Трассировка |
| prometheus | 9090 | Метрики |
| grafana | 3000 | Дашборды |
| elasticsearch | 9201 | Хранение логов |
| logstash | 5044 | Обработка логов |
| kibana | 5601 | Просмотр логов |

---

## Шаг 5: Проверить работоспособность

С локального компьютера (замените `<VM-IP>` на реальный):

```bash
# Health checks
curl -s -o /dev/null -w "WebApi health: %{http_code}\n" http://<VM-IP>:5000/health
curl -s -o /dev/null -w "WebApi ready:  %{http_code}\n" http://<VM-IP>:5000/ready
curl -s -o /dev/null -w "SignalR metrics:%{http_code}\n" http://<VM-IP>:5001/metrics
curl -s http://<VM-IP>:5001/config

# Jaeger трассировка
curl -s -o /dev/null -w "Jaeger: %{http_code}\n" http://<VM-IP>:16686

# Grafana
curl -s -o /dev/null -w "Grafana: %{http_code}\n" http://<VM-IP>:3000
```

### E2E тест: регистрация → вход → загрузка → результат

```bash
# 1. Регистрация
curl -s -X POST http://<VM-IP>:5000/register \
  -H "Content-Type: application/json" \
  -d '{"login":"user1","password":"password123"}'

# 2. Вход — скопировать sessionId из ответа
curl -s -X POST http://<VM-IP>:5000/login \
  -H "Content-Type: application/json" \
  -d '{"login":"user1","password":"password123"}'

# 3. Создать задачу (заменить <sessionId>)
curl -s -X POST http://<VM-IP>:5000/tasks \
  -H "Authorization: Bearer <sessionId>" \
  -F "file=@tests/UnitTests/sample.jpg" \
  -F "filter=Negative" \
  -F "blurRadius=0"

# 4. Проверить статус (через 5-8 сек должен стать Completed)
curl -s -H "Authorization: Bearer <sessionId>" \
  http://<VM-IP>:5000/tasks/<taskId>

# 5. Скачать результат
curl -s -H "Authorization: Bearer <sessionId>" \
  http://<VM-IP>:5000/tasks/<taskId>/result -o result.png

# 6. Доступ чужого пользователя (должен быть 404)
# зарегистрировать второго пользователя и попробовать GET на чужую задачу
```

---

## Шаг 6: Доступ к веб-интерфейсам

Откройте в браузере:

| Сервис | URL | Логин | Пароль |
|--------|-----|-------|--------|
| Веб-клиент | `http://<VM-IP>:5001` | — | — |
| Grafana | `http://<VM-IP>:3000` | `admin` | `admin` (или из `.env`) |
| Jaeger | `http://<VM-IP>:16686` | — | — |
| Prometheus | `http://<VM-IP>:9090` | — | — |
| Kibana | `http://<VM-IP>:5601` | — | — |
| RabbitMQ UI | `http://<VM-IP>:15672` | `guest` | `guest` |

---

## Шаг 7: CI/CD (уже настроен)

В репозитории есть `.github/workflows/ci-cd.yaml` с конвейером:

- **Lint & Static Analysis** — `dotnet format`, сборка, анализ уязвимостей, kubeconform
- **Build & Test** — сборка, тесты с покрытием ≥60%, загрузка артефактов
- **Docker Build** — сборка и пуш образов в GHCR для webapi, worker, signalr
- **Deploy to Minikube** — развёртывание в minikube (только для push в `main`/`master`)

Pipeline запускается автоматически при push в `main`/`master` и при PR в эти ветки. Также можно запустить вручную через вкладку **Actions** в репозитории на GitHub.

---

## Полезные команды

```bash
# Просмотр логов всех сервисов
docker compose logs -f

# Логи конкретного сервиса
docker compose logs -f webapi worker signalr

# Остановка всех сервисов
docker compose down

# Полная очистка (включая тома)
docker compose down -v

# Пересборка после изменений в коде
docker compose up -d --build

# Просмотр запущенных контейнеров
docker compose ps
```

---

## Остановка и очистка

```bash
# Остановить все сервисы (данные сохранятся в томах)
docker compose down

# Удалить все контейнеры, сети и тома
docker compose down -v

# Удалить неиспользуемые образы
docker image prune -a
```

---

## Отладка

Если какой-то сервис не запускается:

```bash
# Посмотреть логи конкретного сервиса
docker compose logs <имя-сервиса>

# Примеры:
docker compose logs webapi
docker compose logs worker
docker compose logs signalr
docker compose logs mongodb
docker compose logs rabbitmq
```

Если порт уже занят на VM, измените `WEBAPI_PORT` в файле `.env` и перезапустите:

```bash
echo "WEBAPI_PORT=5002" >> .env
docker compose up -d
```

Тогда WebApi будет доступен по адресу `http://<VM-IP>:5002`.