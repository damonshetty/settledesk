FROM node:22-bookworm AS build
WORKDIR /src
COPY src/Desk.Web/package.json src/Desk.Web/package-lock.json ./
RUN npm ci
COPY src/Desk.Web/ ./
RUN npm run build

FROM nginx:1.27-alpine
COPY src/Desk.Web/nginx.conf /etc/nginx/conf.d/default.conf
COPY --from=build /src/dist/web/browser /usr/share/nginx/html
