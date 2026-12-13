# graticula.com's receiver for installation reports (ADR-352). Python's standard library and maxminddb, nothing else.
FROM python:3.12-alpine
RUN pip install --no-cache-dir maxminddb==3.3.0 && adduser -D -H -u 10001 telemetry
WORKDIR /app
COPY app.py map.html ./
USER telemetry
EXPOSE 8080
CMD ["python", "-u", "app.py"]
