ARG PYTHON_IMAGE=python:3.12-slim
FROM ${PYTHON_IMAGE}
WORKDIR /relay
COPY relay.py .
USER 65532:65532
ENTRYPOINT ["python", "-B", "relay.py"]
