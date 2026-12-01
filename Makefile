export IMAGE_NAME ?= localhost/backend:latest
SECRET_FILE       ?= secret.yaml
KUBE_FILE         ?= backend-pod.yaml
POD_NAME          ?= chaoslab-stack

.PHONY: help build up start down restart ps logs logs-backend logs-db clean-data secret-init dev-fe dev-be dev-mobile migrate

help:
	@echo "Available commands:"
	@echo "  make build         - Build the container image, backend and web app (IMAGE_NAME=$(IMAGE_NAME))"
	@echo "  make up            - Start the pod stack with secrets and dynamic image substitution"
	@echo "  make start         - Start with deployed db"
	@echo "  make down          - Stop and remove the pod (preserves database data)"
	@echo "  make restart       - Restart the pod stack"
	@echo "  make dev-fe        - Run frontend"
	@echo "  make dev-be        - Run backend"
	@echo "  make dev-mobile    - Run the mobile viewer (Expo dev server)"
	@echo "  make migrate       - Apply EF migrations to the database in Backend/.env.local"
	@echo "  make ps            - Check status of running pods and containers"
	@echo "  make logs          - Follow logs from all containers in the pod"
	@echo "  make logs-backend  - Follow backend container logs"
	@echo "  make logs-db       - Follow postgres container logs"
	@echo "  make clean-data    - Stop pod and delete persistent volume (DESTRUCTIVE)"
	@echo "  make secret-init   - Initialize $(SECRET_FILE) from $(SECRET_FILE).example if missing"

secret-init:
	@if [ ! -f $(SECRET_FILE) ]; then \
		cp $(SECRET_FILE).example $(SECRET_FILE); \
		echo "Created $(SECRET_FILE) from $(SECRET_FILE).example"; \
	fi

build:
	podman build -t $(IMAGE_NAME) -f Backend/Dockerfile .

up: secret-init
	(cat $(SECRET_FILE) && echo "---" && envsubst '$${IMAGE_NAME}' < $(KUBE_FILE)) | podman play kube -

start:
	@echo "Starting backend (http://localhost:5274) and frontend (http://localhost:5173) against the deployed database..."
	@echo "Press Ctrl+C to stop both."
	@$(MAKE) --no-print-directory -j2 dev-be dev-fe

down:
	@if [ -f $(SECRET_FILE) ]; then \
		(cat $(SECRET_FILE) && echo "---" && envsubst '$${IMAGE_NAME}' < $(KUBE_FILE)) | podman play kube --down - ; \
	else \
		podman pod stop $(POD_NAME) 2>/dev/null || true; \
		podman pod rm $(POD_NAME) 2>/dev/null || true; \
	fi

restart: down up

dev-fe: 
	cd Frontend && pnpm run dev

# Stops the pod's backend first: both would run the run executor on one database (NEI-22). make restart brings it back.
dev-be:
	@if podman ps --format '{{.Names}}' 2>/dev/null | grep -qx '$(POD_NAME)-backend'; then \
		podman stop $(POD_NAME)-backend >/dev/null && echo "Stopped the pod's backend; make restart brings it back."; \
	fi
	cd Backend && dotnet run

# Needs Mobile/.env.local (see Mobile/.env.example). A real phone also needs the backend on the LAN:
# cd Backend && dotnet run --urls http://0.0.0.0:5274
dev-mobile:
	cd Mobile && pnpm start

migrate:
	cd Backend && dotnet ef database update

ps:
	podman ps --pod

logs:
	podman pod logs -f --names $(POD_NAME)

logs-backend:
	podman logs -f $(POD_NAME)-backend

logs-db:
	podman logs -f $(POD_NAME)-postgres

clean-data: down
	podman volume rm -f chaoslab-postgres-data chaoslab-backend-reports
