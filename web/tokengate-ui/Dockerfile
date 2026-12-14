# Build the Angular dashboard, then serve it with the unprivileged nginx image.
FROM node:24-alpine AS build
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci
COPY . .
RUN npm run build

# nginx-unprivileged runs as UID 101 and listens on 8080 without root.
FROM nginxinc/nginx-unprivileged:1.30-alpine AS runtime
ARG VERSION=1.0.0
LABEL org.opencontainers.image.title="TokenGate dashboard" \
      org.opencontainers.image.description="Angular operator console for the TokenGate LLM gateway" \
      org.opencontainers.image.source="https://github.com/code-amalps/Triagent" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.licenses="MIT"
# The floating Alpine tag can lag patched packages; update them before adding the site.
# The base image drops to UID 101, so elevate only for the package upgrade.
USER root
RUN apk upgrade --no-cache
USER 101
COPY nginx.conf /etc/nginx/templates/default.conf.template
COPY --from=build /app/dist/tokengate-ui/browser /usr/share/nginx/html
ENV API_HOST=api:8080
EXPOSE 8080
