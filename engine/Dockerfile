FROM python:3.12-slim
RUN apt-get update && apt-get install -y --no-install-recommends libgomp1 && rm -rf /var/lib/apt/lists/*
RUN --mount=type=cache,target=/root/.cache/pip pip install --timeout 120 nvidia-cublas-cu12==12.9.2.10 nvidia-cudnn-cu12==9.8.0.87 nvidia-cuda-runtime-cu12==12.9.79
RUN --mount=type=cache,target=/root/.cache/pip pip install --timeout 120 faster-whisper==1.2.1 ctranslate2==4.6.3 aiohttp
ENV LD_LIBRARY_PATH=/usr/local/lib/python3.12/site-packages/nvidia/cublas/lib:/usr/local/lib/python3.12/site-packages/nvidia/cudnn/lib:/usr/local/lib/python3.12/site-packages/nvidia/cuda_runtime/lib:/usr/local/nvidia/lib:/usr/local/nvidia/lib64
ENV HF_HUB_OFFLINE=1
WORKDIR /app
COPY *.py LICENSE.ustno ustno.tsv ./
CMD ["python", "-B", "-u", "live.py"]
