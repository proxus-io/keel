# Static image of a Keel React app (web/apps/<APP>), built from the repository root:
#
#   docker build -f deploy/ui/Dockerfile --build-arg APP=sample -t keel-sample-ui:dev .
#   docker build -f deploy/ui/Dockerfile --build-arg APP=demo-center --build-arg VITE_KEEL_API=/api -t keel-demo-ui:dev .
#
# The hosts serve no static files, so the UI is its own image (nginx-unprivileged: uid 101, port 8080, read-only root works with
# the two emptyDir mounts of the Helm chart). Vite bakes VITE_* in at build time: by default the UI calls the API on its own
# origin (/api), which the Ingress routes to the host; the OIDC settings are per environment, so build one image per environment
# or keep the defaults behind the same host name.
ARG NODE_IMAGE=node:22-bookworm-slim
ARG NGINX_IMAGE=nginxinc/nginx-unprivileged:1.27-alpine

FROM ${NODE_IMAGE} AS build
# The repository layout is kept (/src/web, /src/samples): the Demo Center bundles its demo sources from samples/ at build time.
WORKDIR /src/web
COPY web/package.json web/package-lock.json web/tsconfig.base.json ./
COPY web/packages ./packages
COPY web/apps ./apps
RUN --mount=type=cache,id=keel-npm,target=/root/.npm npm ci --no-audit --no-fund
COPY samples /src/samples
ARG APP=sample
ARG VITE_KEEL_API=/api
ARG VITE_OIDC_AUTHORITY=
ARG VITE_OIDC_CLIENT_ID=keel-web
RUN if [ -n "$VITE_OIDC_AUTHORITY" ]; then export VITE_OIDC_AUTHORITY; else unset VITE_OIDC_AUTHORITY; fi \
 && VITE_KEEL_API="$VITE_KEEL_API" VITE_OIDC_CLIENT_ID="$VITE_OIDC_CLIENT_ID" npm run build -w "apps/$APP" \
 && find "apps/$APP/dist" -name '*.map' -delete \
 && mv "apps/$APP/dist" /dist

FROM ${NGINX_IMAGE}
COPY deploy/ui/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /dist /usr/share/nginx/html
EXPOSE 8080
