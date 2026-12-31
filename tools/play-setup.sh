#!/usr/bin/env bash
# One-time setup, run in Google Cloud Shell. Lets this repository's main branch
# (and nothing else) sign in to Google as a robot account that uploads to Play.
# No key or password is created. Safe to run again.
set -euo pipefail

REPO_ID=1461799719 # ericleefriedman/healthpulse; stays the same if the repo is renamed
POOL=github
PROVIDER=healthpulse
ACCOUNT=play-publisher

main() {
  local project number email pool

  project=$(gcloud projects list --filter='projectId:healthpulse-play-* AND lifecycleState:ACTIVE' --format='value(projectId)' --limit=1)
  if [ -z "$project" ]; then
    project="healthpulse-play-$(date +%s)"
    echo "Creating the Google Cloud project $project..."
    gcloud projects create "$project" --name="HealthPulse Play" --quiet
  fi
  number=$(gcloud projects describe "$project" --format='value(projectNumber)')
  email="$ACCOUNT@$project.iam.gserviceaccount.com"
  pool="projects/$number/locations/global/workloadIdentityPools/$POOL"

  echo "Turning on the Google Play API (can take a minute)..."
  gcloud services enable androidpublisher.googleapis.com iam.googleapis.com \
    iamcredentials.googleapis.com sts.googleapis.com --project="$project" --quiet

  echo "Creating the robot account..."
  gcloud iam service-accounts describe "$email" --project="$project" >/dev/null 2>&1 ||
    retry gcloud iam service-accounts create "$ACCOUNT" --project="$project" \
      --display-name="HealthPulse Play publisher" --quiet

  echo "Connecting it to GitHub..."
  gcloud iam workload-identity-pools describe "$POOL" --project="$project" --location=global >/dev/null 2>&1 ||
    retry gcloud iam workload-identity-pools create "$POOL" --project="$project" --location=global \
      --display-name="GitHub Actions" --quiet
  gcloud iam workload-identity-pools providers describe "$PROVIDER" --project="$project" --location=global \
    --workload-identity-pool="$POOL" >/dev/null 2>&1 ||
    retry gcloud iam workload-identity-pools providers create-oidc "$PROVIDER" --project="$project" \
      --location=global --workload-identity-pool="$POOL" --display-name="HealthPulse main branch" \
      --issuer-uri="https://token.actions.githubusercontent.com" \
      --attribute-mapping="google.subject=assertion.sub,attribute.repository_id=assertion.repository_id" \
      --attribute-condition="assertion.repository_id == '$REPO_ID' && assertion.ref == 'refs/heads/main'" --quiet
  retry gcloud iam service-accounts add-iam-policy-binding "$email" --project="$project" \
    --role=roles/iam.workloadIdentityUser \
    --member="principalSet://iam.googleapis.com/$pool/attribute.repository_id/$REPO_ID" --quiet >/dev/null

  cat <<EOF

Done. Copy these two lines (neither is a password):

PLAY_SERVICE_ACCOUNT: $email
PLAY_IDENTITY_PROVIDER: $pool/providers/$PROVIDER
EOF
}

# New Google Cloud resources can take a couple of minutes to work everywhere.
retry() {
  local try
  for try in {1..18}; do
    "$@" </dev/null && return
    echo "Google isn't ready yet, trying again..."
    sleep 10
  done
  echo "This step kept failing: $*" >&2
  return 1
}

main
