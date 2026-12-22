# ===== 可自訂變數 =====
REGISTRY ?=                          # 例：myacr.azurecr.io（可留空＝只建本機）
IMAGE_NAME ?= mockcncserver
# VERSION 也可改成 $(shell date +%Y.%m.%d-%H%M)（註解不可接在值後面，空白會混進映像名稱）
VERSION ?= 0.0.1
DOCKERFILE ?= Dockerfile
# 目前只有 dev 環境
ENV ?= dev

# 依照環境設定 docker compose 的 project name
COMPOSE_PROJECT_NAME ?= mockcnc-$(ENV)

# 產生通用 Tag（<version>-<env>）
define tag_for
$(if $(REGISTRY),$(REGISTRY)/,)$(IMAGE_NAME):$(VERSION)-$(1)
endef

# ===== 內部對應 =====
DOTNET_ENV_DEV = Development

# 驗證 ENV 並映射到 .NET 環境與容器名
VALID_ENVS := dev
ifeq (,$(filter $(ENV),$(VALID_ENVS)))
  $(error ENV 必須是 $(VALID_ENVS))
endif

ifeq ($(ENV),dev)
  DOTNET_ENV := $(DOTNET_ENV_DEV)
  CONTAINER_NAME ?= mockcnc-dev
endif

# 萬一上面沒設定到，給一個預設值避免空字串
DOTNET_ENV ?= Development

TAG := $(call tag_for,$(ENV))

# ===== 基本指令封裝 =====
define build_env
	docker build \
		--build-arg DOTNET_ENV=$(1) \
		-f $(DOCKERFILE) \
		-t $(2) .
endef

define push_tag
	@if [ -n "$(REGISTRY)" ]; then \
		echo "Pushing $(1) ..."; \
		docker push $(1); \
	else \
		echo "REGISTRY 未設定 跳過 push 步驟"; \
	fi
endef

# ===== 泛用目標（由 ENV 控制）=====
build:
	$(call build_env,$(DOTNET_ENV),$(TAG))

push:
	$(call push_tag,$(TAG))

up:
	IMAGE_NAME=$(IMAGE_NAME) IMAGE_TAG=$(VERSION)-$(ENV) \
	CONTAINER_NAME=$(CONTAINER_NAME) \
	ASPNETCORE_ENVIRONMENT=$(DOTNET_ENV) DOTNET_ENVIRONMENT=$(DOTNET_ENV) \
	docker compose -p $(COMPOSE_PROJECT_NAME) \
		-f docker-compose.yml \
		-f docker-compose.$(ENV).yml \
		up -d

down:
	docker compose -p $(COMPOSE_PROJECT_NAME) \
		-f docker-compose.yml \
		-f docker-compose.$(ENV).yml \
		down

deploy: build push up

# ===== 相容別名（不想帶 ENV 也可用）=====
build-dev:     ; $(MAKE) ENV=dev build

push-dev:      ; $(MAKE) ENV=dev push

up-dev:        ; $(MAKE) ENV=dev up

down-dev:      ; $(MAKE) ENV=dev down

deploy-dev:     ; $(MAKE) ENV=dev deploy

.PHONY: build push up down deploy \
        build-dev \
        push-dev \
        up-dev \
        down-dev \
        deploy-dev
