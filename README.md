# K8S LEARNING PROJECT

This is a simple app with:
* api
* frontend
* sql
* redis

It runs locally and I'll try and k8s-ize it and then deploy on Azure with Terraform. Cross your fingers.



### Run locally:
db & redis: 
* `docker-compose up -d`

api:
* `cd api`
* `dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=localhost,1433;Database=TodoDb;User Id=sa;Password=YourStrong!Passw0rd;TrustServerCertificate=True"`
* `dotnet user-secrets set "ConnectionStrings:Redis" "localhost:6379"`

frontend: 
* `cd frontend && ng serve`