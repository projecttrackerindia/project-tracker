# syntax=docker/dockerfile:1.10
# Images are pinned by digest so every build uses exactly the same base; Dependabot proposes updates.
FROM node:22.24.0-alpine3.25@sha256:83d923b3c7447fd998cbada9d918d67f64efc7375a104f4ce681f0e8cd496400 AS build
WORKDIR /app
ENV CI=true
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
RUN npm run build

# Unprivileged nginx (runs as uid 101, listens on 8080). The only writable paths it needs are /tmp
# and /var/cache/nginx, so it also runs with a read-only root filesystem plus a tmpfs there.
FROM nginxinc/nginx-unprivileged:1.30.6-alpine3.24@sha256:f5116ed4606f3eb015dd4a8e28cb9b351476dc0ad4bc6e9f93b19cec130cdf03
COPY --chown=root:root --chmod=0444 nginx.conf /etc/nginx/conf.d/default.conf
# No --chmod here: Docker would give the new snippets folder the same mode, and nginx could not open it.
COPY --chown=root:root security-headers.conf /etc/nginx/snippets/security-headers.conf
COPY --from=build --chown=root:root /app/dist /usr/share/nginx/html
EXPOSE 8080
USER 101
HEALTHCHECK --interval=30s --timeout=3s --retries=3 CMD ["wget", "-q", "-O", "/dev/null", "http://127.0.0.1:8080/"]
