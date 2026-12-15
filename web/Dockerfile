# syntax=docker/dockerfile:1
# Base images are pinned by digest (Dependabot updates tag and digest together): a re-pushed tag can't change what is built.
FROM node:24-alpine@sha256:0b019592717d952c939500c73f855a8441f7b6d0b9ad4b4cdcaf086c7de477c4 AS build
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci
COPY . .
# "true" shows the demo accounts on the login page (docker compose does); off by default.
ARG VITE_DEMO_ACCOUNTS=false
RUN VITE_DEMO_ACCOUNTS="$VITE_DEMO_ACCOUNTS" npm run build

# Unprivileged variant: nginx runs as uid 101, not root, and therefore listens on 8080.
FROM nginxinc/nginx-unprivileged:1.31-alpine@sha256:b5047b9b76845eac124358373c6852377c52e4b05834a47647e955dd91cb8f1e
# The API upstream is configurable: on start the image renders /etc/nginx/templates/*.template with envsubst
# into /etc/nginx/conf.d. The filter limits substitution to API_UPSTREAM, so nginx's own $variables stay intact.
ENV API_UPSTREAM=http://api:8080 \
    NGINX_ENVSUBST_FILTER=^API_UPSTREAM$
COPY nginx.conf.template /etc/nginx/templates/default.conf.template
COPY --from=build /app/dist /usr/share/nginx/html
EXPOSE 8080
