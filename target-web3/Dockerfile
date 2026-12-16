FROM node:22-alpine AS builder
WORKDIR /app
RUN apk add --no-cache libc6-compat
COPY package.json ./
RUN npm install
COPY . .
RUN npm run build

FROM node:22-alpine AS runner
WORKDIR /app
RUN apk add --no-cache nginx \
    && mkdir -p /run/nginx /var/log/nginx
ENV NODE_ENV=production
ENV HOST=127.0.0.1
ENV PORT=3000
COPY --from=builder /app/.output ./.output
COPY nginx.conf /etc/nginx/nginx.conf
COPY docker-entrypoint.sh /usr/local/bin/docker-entrypoint.sh
RUN sed -i 's/\r$//' /usr/local/bin/docker-entrypoint.sh \
    && chmod +x /usr/local/bin/docker-entrypoint.sh \
    && nginx -t
EXPOSE 80
CMD ["/usr/local/bin/docker-entrypoint.sh"]
