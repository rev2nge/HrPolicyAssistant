# syntax=docker/dockerfile:1.7
# Angular build → static files served by unprivileged nginx, which also proxies /api to the API container
# (same origin → no CORS, and the SPA's config.json keeps apiBaseUrl empty).

FROM node:22-alpine AS build
WORKDIR /app
ENV NG_CLI_ANALYTICS=false

COPY package*.json ./
RUN --mount=type=cache,target=/root/.npm \
    if [ -f package-lock.json ]; then npm ci; else npm install; fi

COPY . .
RUN npx ng build --configuration production

FROM nginxinc/nginx-unprivileged:1.27-alpine
COPY nginx.conf /etc/nginx/conf.d/default.conf
COPY security-headers.conf /etc/nginx/snippets/security-headers.conf
COPY --from=build /app/dist/hr-policy-web/browser /usr/share/nginx/html
EXPOSE 8080
