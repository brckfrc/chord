# Chord Frontend Dockerfile
# Multi-stage build for React/Vite application

# ===========================================
# Stage 1: Build
# ===========================================
FROM node:24-alpine@sha256:deb5d6677935319519001805859a80efb24b45a7e9e291f574809f3b938eba6f AS build

WORKDIR /app

# Copy package files first for better caching
COPY package*.json ./

# Install dependencies
RUN npm ci --silent

# Copy source code
COPY . .

# Build arguments for environment variables
ARG VITE_API_BASE_URL
ARG VITE_SIGNALR_BASE_URL

# Set build-time environment variables
ENV VITE_API_BASE_URL=${VITE_API_BASE_URL}
ENV VITE_SIGNALR_BASE_URL=${VITE_SIGNALR_BASE_URL}

# Build the application
RUN npm run build

# ===========================================
# Stage 2: Production
# ===========================================
FROM nginx:alpine@sha256:25a0ee122bb000ec1286aa01f6dd34c8e01fb1a2c730e723398c513093cdc2c8 AS production

# apk upgrade: nginx:alpine taban imaji Alpine guvenlik yamasindan sonra hemen
# yeniden derlenmiyor (Ekim 2026: brotli-libs 1.2.0-r1 tasiyordu, yamali
# 1.2.1-r0 cikmisti) -> derleme aninda guncel Alpine paketleri alinir.
RUN apk upgrade --no-cache

# Remove default nginx config
RUN rm /etc/nginx/conf.d/default.conf

# Copy custom nginx config
COPY nginx.conf /etc/nginx/conf.d/default.conf

# Copy built files from build stage
COPY --from=build /app/dist /usr/share/nginx/html

# Expose port
EXPOSE 80

# Health check
HEALTHCHECK --interval=30s --timeout=3s --start-period=5s --retries=3 \
    CMD wget -q --spider http://127.0.0.1:80/health || exit 1

# Start nginx
CMD ["nginx", "-g", "daemon off;"]


