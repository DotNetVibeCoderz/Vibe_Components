# Deploying the CivilEngineering.Net cluster

Container image, Docker Compose file and Kubernetes manifests for `tools/CivilEngineering.ClusterHost`. The concepts, API and configuration are in [docs/en/cluster.md](../docs/en/cluster.md).

| File | Purpose |
|---|---|
| `Dockerfile` | Multi-stage build: Rust kernels (CPU build), `dotnet publish`, ASP.NET Core runtime image running as the non-root `app` user (UID 1654) |
| `docker-compose.yml` | One coordinator and N workers on one Docker host |
| `tenants.example.json` | Example tenants. Replace the keys before use |
| `kubernetes/` | Namespace, ConfigMap and Secret, coordinator Deployment and Service, worker Deployment and HorizontalPodAutoscaler, `kustomization.yaml` |

## Image

Run the build from the `CivilEngineering.Net` folder:

```bash
docker build -f deploy/Dockerfile -t cenet-cluster:0.2.0 .
```

## Docker Compose

```bash
export CENET_CLUSTER_WORKER_TOKEN=$(openssl rand -hex 24)
docker compose -f deploy/docker-compose.yml up --build --scale worker=4
curl -H "X-Api-Key: change-me-acme" http://localhost:8080/api/v1/job-types
```

## Kubernetes

```bash
kubectl apply -f deploy/kubernetes/namespace.yaml
kubectl -n cenet-cluster create secret generic cenet-cluster-secrets \
  --from-literal=worker-token=$(openssl rand -hex 24) --from-file=tenants.json=./tenants.json
kubectl apply -k deploy/kubernetes          # config.yaml contains placeholder secrets; skip it if you created your own
kubectl -n cenet-cluster port-forward svc/cenet-coordinator 8080:8080
```

Push the image to a registry your cluster can pull from, and change `image:` in `coordinator.yaml` and `worker.yaml` to match. The HorizontalPodAutoscaler scales workers on CPU and needs metrics-server.

## Notes

- The coordinator keeps jobs, tasks and results in memory. Run exactly one replica. A restart loses queued and running jobs, so clients resubmit them.
- Workers are stateless. When one dies, its lease expires (`CENET_CLUSTER_LEASE_SECONDS`) and the task runs on another worker.
- Store tenant keys as `apiKeySha256` (lower-case hex SHA-256 of the key) so the plain keys are never stored or logged.
- Put TLS in front of the Service, for example with an Ingress. The host speaks plain HTTP.
- These files were checked with a YAML parser. Docker was not available on the build machine, so the image build is untested there.

Made by Gravicode Studios, led by Kang Fadhil.
