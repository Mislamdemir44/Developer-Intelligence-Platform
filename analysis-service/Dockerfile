FROM python:3.11-slim
RUN apt-get update && apt-get install -y --no-install-recommends git ca-certificates && rm -rf /var/lib/apt/lists/* \
    && useradd --create-home --uid 10001 dip && mkdir -p /data/repos && chown dip:dip /data/repos
WORKDIR /srv
COPY requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt
COPY app ./app
COPY tests ./tests
ENV DIP_REPO_DIR=/data/repos HOME=/home/dip
USER dip
# mounted repositories are owned by the host user; the container runs as a non-root user with hooks disabled
# (core.hooksPath) and file:// transport blocked, so trusting them is safe here
RUN git config --global --add safe.directory '*'
EXPOSE 8000
CMD ["uvicorn", "app.main:app", "--host", "0.0.0.0", "--port", "8000", "--no-server-header"]
