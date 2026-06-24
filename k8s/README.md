### namespace.yaml
- A Kubernetes Namespace is just a logical partition inside a single cluster — a way to group related resources together and keep them isolated from other things running in the same cluster. 
- With a dedicated todoapp namespace, all 4 pieces (db, redis, api, frontend) live together, isolated from anything else you might run on this cluster later, and kubectl delete namespace todoapp cleanly tears down the whole app in one shot.
- `kubectl apply -f k8s/namespace.yaml`



### secret.yaml
- A Secret is a Kubernetes object for storing sensitive config (passwords, connection strings, tokens) separately from your app's code/image, so Pods can pull them in at runtime as environment variables or mounted files instead of having them hardcoded.

A few things worth understanding in this file:

* stringData vs data — data requires you to pre-base64-encode every value yourself; stringData lets you write plain text and Kubernetes encodes it for you when the object is stored. Purely a convenience, same result.
Base64 is not encryption. kubectl get secret todoapp-secrets -n todoapp -o yaml will show these values base64-encoded, but anyone with kubectl get access (or API access) can trivially decode them. Real protection comes from RBAC (who can read Secrets) and, for production, encryption-at-rest or an external secret manager — this is the "use env vars, but back them with something better in prod" point from our earlier conversation.
* The key names match the __ env-var convention (ConnectionStrings__DefaultConnection) on purpose — when this Secret's keys are injected as container env vars into the API Pod, ASP.NET Core's config system will pick them straight up exactly like it does for real environment variables, no code changes needed.
* Server=db,1433 — db here isn't a hostname yet, it's the name we're about to give the SQL Server Service in the next step. Kubernetes gives every Service a DNS name resolvable from any Pod in the same namespace, so db alone (or db.todoapp.svc.cluster.local fully qualified) will resolve once that Service exists.
Apply it the same way:


- apply with: `kubectl apply -f k8s/secret.yaml`



### db.yaml
Three resources here, working together — --- just separates multiple objects in one YAML file.

1. PersistentVolumeClaim (db-data)
SQL Server writes its actual database files to disk inside the container at /var/opt/mssql. Containers are ephemeral by design — if the Pod gets rescheduled or restarted, a fresh container starts with an empty filesystem, and you'd lose TodoDb entirely. A PVC is a request for durable storage that outlives any single Pod. ReadWriteOnce means it can be mounted by one Pod at a time (fine here — we're only ever running one db replica). Behind the scenes minikube auto-provisions the actual storage (a PersistentVolume) to satisfy this claim, using the storage-provisioner addon you saw get enabled when minikube started.

2. Deployment (db)
This is the workload itself — it manages a set of identical Pods matching selector.matchLabels: app: db and keeps that many running (replicas: 1) at all times, restarting the Pod automatically if it crashes. I used replicas: 1 deliberately: SQL Server isn't built to have multiple independent instances writing to the same files, so scaling this to 2+ would just mean two databases that don't know about each other (a real production setup would use a clustered SQL Server config or a managed Azure SQL instance instead — something to keep in mind for your later Terraform/Azure step).

The volumeMounts + volumes pair is what actually wires the PVC into the container: volumes declares "this Pod has access to the db-data PVC," and volumeMounts says "mount it at this path inside the container."

MSSQL_SA_PASSWORD is pulled from the todoapp-secrets Secret via secretKeyRef rather than hardcoded — this is the env-var injection mechanism we talked about for production secrets.

3. Service (db)
Pods get random, ephemeral IPs — you can't reliably point the API at a Pod IP directly. A Service gives a stable DNS name (db) and IP that load-balances to whichever Pod(s) currently match selector: app: db. This is the exact thing that makes Server=db,1433 in our Secret resolve correctly. No type specified means it defaults to ClusterIP — only reachable from inside the cluster, which is correct here since nothing outside the cluster should talk to the database directly.

One thing to flag before we apply anything: the db Deployment references image: db:latest, which only exists in your Docker Desktop engine right now — minikube runs its own separate Docker daemon and won't be able to find it. We'll need to either rebuild the image inside minikube's daemon or run minikube image load before this Deployment can actually start a Pod. We'll handle that in the apply step at the end.



### redis.yaml
same pattern as db.yaml but no PersistentVolumeClaim



### api.yaml
Targeted env injection. Instead of pulling the whole Secret in at once (envFrom.secretRef), I used individual valueFrom.secretKeyRef entries to grab just the two keys the API actually needs (ConnectionStrings__DefaultConnection, ConnectionStrings__Redis). It deliberately skips MSSQL_SA_PASSWORD — the API has no business knowing the raw SA password, only the connection string that embeds it. Smaller blast radius if this Pod's env were ever dumped/leaked.

readinessProbe and livenessProbe. These are how Kubernetes finds out whether your app is actually working, rather than just "the container process started":

readinessProbe controls whether the Pod receives traffic from its Service at all. This matters a lot here: Program.cs runs Database.Migrate() on startup before the app starts serving HTTP — there's a real window where the process is running but not yet ready to handle requests. Without a readiness probe, the Service would route traffic to it immediately and requests would fail or hang during that window.
livenessProbe controls whether Kubernetes considers the Pod healthy long-term. If it starts failing repeatedly, Kubernetes kills and restarts the container — e.g. if the app deadlocks but the process is technically still running.

I pointed both at GET /api/todos — a real endpoint from TodosController.cs that touches both SQL Server and Redis, so a passing probe actually proves the whole chain (api → db → cache) works, not just that the web server is up. The honest trade-off: it does real DB/cache work on every probe tick instead of being a cheap dedicated check. Fine for a toy app; in a real production API you'd typically add a lightweight /health endpoint instead.



### frontend.yaml
Service types — why frontend is different from db/redis/api.

Every Service so far defaulted to type: ClusterIP — only reachable inside the cluster, by other Pods. That's correct for db, redis, and api: nothing outside the cluster has any business talking to them directly. frontend is the opposite case — actual users need to reach it from outside, so ClusterIP alone won't work. There are a few ways to expose something externally:

NodePort (what I used) — opens a fixed port (here, 30080) on every node in the cluster, and traffic hitting <any-node-ip>:30080 gets routed to the Service. Simple, works everywhere including minikube, but clunky for production (you're exposing a high, unmemorable port directly on machines).
LoadBalancer — asks the cloud provider to provision an actual external load balancer with its own IP, which forwards to the Service. This is what you'd use on AKS once we get to the Terraform/Azure step — but it does nothing useful on bare minikube unless you run minikube tunnel to simulate one.
Ingress (a separate resource, not a Service type) — an HTTP(S) router sitting in front of one or more Services, giving you hostnames/paths instead of raw ports. The "real" production answer, but more moving parts than we need for a first pass.

NodePort is the right tool for "get this working on minikube right now"; once we're on AKS I'd switch this to LoadBalancer (one-line change) or introduce an Ingress.



### Build images inside minikube
When minikube runs with the docker driver, the cluster is itself a Docker container, and inside that container minikube runs its own separate Docker daemon to pull/run the actual workload images (db, redis, api, frontend Pods). That inner daemon is completely separate from Docker Desktop's daemon on your host — images you docker build normally only exist in the host daemon, so the cluster can't see them at all. That's exactly the gap our manifests are currently blocked on (imagePullPolicy: IfNotPresent + an image minikube has never heard of = ImagePullBackOff).

So we:
minikube image load <image>:<tag> — build normally with docker build against your host's Docker Desktop daemon (like we already did for the test builds), then copy the finished image into minikube's daemon with this command. Simple, one command per image, no environment-switching.

#### Build images on the host Docker daemon
docker build -t db:latest ./db
docker build -t redis:latest ./redis
docker build -t api:latest ./api
docker build -t frontend:latest ./frontend

#### Load them into minikube's internal Docker daemon
minikube image load db:latest
minikube image load redis:latest
minikube image load api:latest
minikube image load frontend:latest

#### Apply manifests in dependency order
kubectl apply -f k8s/namespace.yaml
kubectl apply -f k8s/secret.yaml
kubectl apply -f k8s/db.yaml
kubectl apply -f k8s/redis.yaml
kubectl apply -f k8s/api.yaml
kubectl apply -f k8s/frontend.yaml

#### Check status
kubectl get pods -n todoapp -o wide
kubectl logs -n todoapp -l app=api --tail=50

#### Access the app from Windows (docker driver doesn't expose the node IP directly)
kubectl port-forward -n todoapp svc/frontend 8081:80
then browse http://localhost:8081
then Ctrl + C to kill the port-forwarding

#### Update
say you need to rebuild api:
1. Make your code change in api/, then rebuild the image
docker build -t api:latest ./api
2. Scale the Deployment to zero so nothing is holding the old image
kubectl scale deployment/api -n todoapp --replicas=0
3. Remove the stale image from minikube's daemon, then load the new one
minikube image rm api:latest
minikube image load api:latest
4. Scale back up
kubectl scale deployment/api -n todoapp --replicas=1
5. Watch it come up, check logs if anything's wrong
kubectl get pods -n todoapp -w
kubectl logs -n todoapp -l app=api --tail=50

#### Stop & Delete
minikube stop
minikube delete