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

# The official nginx, slim: security fixes arrive there first. Made to run as uid 101 on port 8080: everything it writes goes to /tmp,
# so it also runs with a read-only root filesystem plus a tmpfs there. go-live.sh refuses to release when it has known critical holes.
FROM nginx:1.30.9-alpine-slim@sha256:2192246648c6f5e77d39051cc572201eca0eb006a4bad0347eeab4768415b682
RUN sed -i -e '/^user /d' -e 's,^pid .*,pid /tmp/nginx.pid;,' \
    -e 's,^http {,&\n    client_body_temp_path /tmp/client_temp; proxy_temp_path /tmp/proxy_temp; fastcgi_temp_path /tmp/fastcgi_temp; uwsgi_temp_path /tmp/uwsgi_temp; scgi_temp_path /tmp/scgi_temp;,' /etc/nginx/nginx.conf \
  && grep -q '^pid /tmp/nginx.pid;' /etc/nginx/nginx.conf && grep -q client_temp /etc/nginx/nginx.conf
COPY --chown=root:root --chmod=0444 nginx.conf /etc/nginx/conf.d/default.conf
# No --chmod here: Docker would give the new snippets folder the same mode, and nginx could not open it.
COPY --chown=root:root security-headers.conf /etc/nginx/snippets/security-headers.conf
COPY --from=build --chown=root:root /site/out /usr/share/nginx/html
EXPOSE 8080
USER 101
HEALTHCHECK --interval=30s --timeout=3s --retries=3 CMD ["wget", "-q", "-O", "/dev/null", "http://127.0.0.1:8080/"]
