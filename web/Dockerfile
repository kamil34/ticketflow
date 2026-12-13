# syntax=docker/dockerfile:1
FROM node:24-alpine AS build
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci
COPY . .
RUN npm run build

# Unprivileged variant: nginx runs as uid 101, not root, and therefore listens on 8080.
FROM nginxinc/nginx-unprivileged:1.31-alpine
# The API upstream is configurable: on start the image renders /etc/nginx/templates/*.template with envsubst
# into /etc/nginx/conf.d. The filter limits substitution to API_UPSTREAM, so nginx's own $variables stay intact.
ENV API_UPSTREAM=http://api:8080 \
    NGINX_ENVSUBST_FILTER=^API_UPSTREAM$
COPY nginx.conf.template /etc/nginx/templates/default.conf.template
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 8080
