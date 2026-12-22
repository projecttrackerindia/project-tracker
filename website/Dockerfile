# syntax=docker/dockerfile:1.10
# Images are pinned by digest so every build uses exactly the same base; Dependabot proposes updates.
FROM node:22.24.0-alpine3.25@sha256:83d923b3c7447fd998cbada9d918d67f64efc7375a104f4ce681f0e8cd496400 AS build
WORKDIR /site
ENV CI=true NEXT_TELEMETRY_DISABLED=1
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
# Set at build time, e.g. --build-arg NEXT_PUBLIC_APP_URL=https://app.projecttracker.in
ARG NEXT_PUBLIC_APP_URL
ARG NEXT_PUBLIC_SITE_URL
ARG NEXT_PUBLIC_SUPPORT_EMAIL=support@projecttracker.in
ENV NEXT_PUBLIC_APP_URL=$NEXT_PUBLIC_APP_URL NEXT_PUBLIC_SITE_URL=$NEXT_PUBLIC_SITE_URL NEXT_PUBLIC_SUPPORT_EMAIL=$NEXT_PUBLIC_SUPPORT_EMAIL
RUN npm run build

# Unprivileged nginx (uid 101, port 8080); works with a read-only root filesystem plus tmpfs on /tmp.
FROM nginxinc/nginx-unprivileged:1.30.6-alpine3.24@sha256:f5116ed4606f3eb015dd4a8e28cb9b351476dc0ad4bc6e9f93b19cec130cdf03
COPY --chown=root:root --chmod=0444 nginx.conf /etc/nginx/conf.d/default.conf
# No --chmod here: Docker would give the new snippets folder the same mode, and nginx could not open it.
COPY --chown=root:root security-headers.conf /etc/nginx/snippets/security-headers.conf
COPY --from=build --chown=root:root /site/out /usr/share/nginx/html
EXPOSE 8080
USER 101
HEALTHCHECK --interval=30s --timeout=3s --retries=3 CMD ["wget", "-q", "-O", "/dev/null", "http://127.0.0.1:8080/"]
