# syntax=docker/dockerfile:1
FROM node:22-alpine AS build
WORKDIR /site
COPY package.json package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY . .
# Set these at build time, e.g. --build-arg NEXT_PUBLIC_APP_URL=https://app.yourcompany.in
ARG NEXT_PUBLIC_APP_URL
ARG NEXT_PUBLIC_SITE_URL
ARG NEXT_PUBLIC_SALES_EMAIL
ARG NEXT_PUBLIC_SUPPORT_EMAIL
RUN npm run build

FROM nginxinc/nginx-unprivileged:1.27-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /site/out /usr/share/nginx/html
EXPOSE 8080
