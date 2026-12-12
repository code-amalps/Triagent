# Build the Angular dashboard, then serve it with the unprivileged nginx image.
FROM node:24-alpine AS build
WORKDIR /app
COPY package.json package-lock.json ./
RUN npm ci
COPY . .
RUN npm run build

# nginx-unprivileged runs as UID 101 and listens on 8080 without root.
FROM nginxinc/nginx-unprivileged:1.27-alpine AS runtime
COPY nginx.conf /etc/nginx/templates/default.conf.template
COPY --from=build /app/dist/tokengate-ui/browser /usr/share/nginx/html
ENV API_HOST=api:8080
EXPOSE 8080
