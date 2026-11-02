// ── REQUIRED: Jenkins agent prerequisites ────────────────────────────────────
//   • .NET 10 SDK  (dotnet CLI must be on PATH)
//   • Docker daemon accessible (host socket-mount or DinD sidecar)
//   • Git 2.x
//   • Node.js matching tools/email-templates/.nvmrc and npm (email template check)
//   • (Optional) dotnet-gitversion 6.x on PATH — pipeline falls back to
//     `git describe` when absent
//
// ── TEAM CONFIGURATION ───────────────────────────────────────────────────────
//   Search for "TEAM CONFIGURATION" comments in this file to find every value
//   your team must customize before going to production:
//   • DOCKER_REGISTRY parameter default
//   • IMAGE_NAME parameter default
//   • Credentials IDs in withCredentials blocks
//   • Deploy commands in the Push and Deploy placeholder stages
//   • DEPLOY_URL parameter default (smoke-test target)
// ─────────────────────────────────────────────────────────────────────────────

pipeline {
    // ADR-JENKINS-2: single preconfigured agent — avoids per-stage DinD complexity.
    // Testcontainers (integration tests) requires access to the host Docker socket.
    agent any

    // ── Parameters (REQ-JENKINS-PARAMS) ──────────────────────────────────────
    parameters {
        // TEAM CONFIGURATION — set your registry and image name here
        string(
            name: 'DOCKER_REGISTRY',
            defaultValue: '',
            description: 'Container registry host, e.g. ghcr.io/your-org'
        )
        string(
            name: 'IMAGE_NAME',
            defaultValue: 'modular-monolith',
            description: 'Image repository name inside the registry'
        )
        string(
            name: 'DOTNET_VERSION',
            defaultValue: '10.0',
            description: '.NET SDK channel used by this project'
        )
        booleanParam(
            name: 'RUN_INTEGRATION_TESTS',
            defaultValue: true,
            // REQUIRED: agent must expose a Docker daemon (DinD or socket-mount)
            description: 'Run integration tests — requires Docker daemon on the agent'
        )
        // TEAM CONFIGURATION — set to the deployed URL after wiring Deploy stage
        string(
            name: 'DEPLOY_URL',
            defaultValue: '',
            description: 'Base URL for smoke test, e.g. https://your-app.example.com. Leave empty to skip smoke test.'
        )
    }

    // ── Environment (REQ-JENKINS-01) ─────────────────────────────────────────
    environment {
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        DOTNET_NOLOGO               = '1'
        SOLUTION                    = 'ModularMonolith.slnx'
        // APP_VERSION is set dynamically in the Determine Version stage
        APP_VERSION                 = ''
    }

    options {
        timestamps()
        ansiColor('xterm')
        // Discard old builds — keep last 10 runs and last 30 days
        buildDiscarder(logRotator(numToKeepStr: '10', daysToKeepStr: '30'))
    }

    stages {

        // ── Stage 1: Checkout (REQ-JENKINS-03) ───────────────────────────────
        stage('Checkout') {
            steps {
                // Full-history clone — REQUIRED for GitVersion to compute semver correctly.
                // CloneOption(depth:0, shallow:false) overrides any agent-level shallow default.
                checkout([
                    $class: 'GitSCM',
                    branches: scm.branches,
                    extensions: [
                        [
                            $class  : 'CloneOption',
                            shallow : false,
                            depth   : 0,
                            noTags  : false,
                            timeout : 10
                        ],
                        [
                            $class      : 'LocalBranch',
                            localBranch : '**'
                        ]
                    ],
                    userRemoteConfigs: scm.userRemoteConfigs
                ])
            }
        }

        // ── Stage 2: Determine Version (REQ-JENKINS-04) ──────────────────────
        stage('Determine Version') {
            steps {
                script {
                    try {
                        // ADR-JENKINS-3: prefer dotnet-gitversion for accurate semver
                        def json = sh(
                            script: 'dotnet-gitversion /output json',
                            returnStdout: true
                        ).trim()
                        env.APP_VERSION = readJSON(text: json).SemVer
                    } catch (Exception e) {
                        // Fallback when dotnet-gitversion is not installed on the agent
                        echo "GitVersion CLI unavailable (${e.message}); falling back to git describe"
                        def tag = sh(
                            script: 'git describe --tags --abbrev=0 2>/dev/null || echo 0.0.0',
                            returnStdout: true
                        ).trim()
                        def sha = sh(
                            script: 'git rev-parse --short HEAD',
                            returnStdout: true
                        ).trim()
                        env.APP_VERSION = "${tag}-${sha}"
                    }
                    echo "APP_VERSION=${env.APP_VERSION}"
                }
            }
        }

        // ── Stage 3: Restore (REQ-JENKINS-05) ────────────────────────────────
        stage('Restore') {
            steps {
                // CI=true suppresses Husky.Net git-hook installation
                withEnv(['CI=true']) {
                    sh "dotnet restore ${SOLUTION}"
                }
            }
        }

        stage('Dependency Security') {
            steps {
                sh 'bash scripts/check-vulnerable-packages.sh'
            }
        }

        // ── Email templates: compiled MJML output must match the sources ─────
        stage('Email Templates') {
            steps {
                sh 'bash scripts/check-email-templates.sh'
            }
        }

        // ── Stage 4: Test — Unit + Architecture in parallel (REQ-JENKINS-06) ─
        stage('Test') {
            steps {
                parallel(
                    'Unit Tests': {
                        sh 'dotnet test tests/UnitTests/ --no-restore --verbosity minimal --logger trx --results-directory TestResults/Unit'
                    },
                    'Architecture Tests': {
                        sh 'dotnet test tests/ArchitectureTests/ --no-restore --verbosity minimal --logger trx --results-directory TestResults/Architecture'
                    }
                )
            }
        }

        // ── Stage 5: Integration Tests (REQ-JENKINS-07) ───────────────────────
        stage('Integration Tests') {
            // REQUIRED: agent must have a Docker daemon accessible (DinD or socket-mount)
            // so that Testcontainers can start postgres:17-alpine and redis:7-alpine.
            when {
                expression { return params.RUN_INTEGRATION_TESTS }
            }
            steps {
                sh 'dotnet test tests/IntegrationTests/ --no-restore --verbosity normal --logger trx --results-directory TestResults/Integration'
            }
        }

        // ── Stage 6: Build Docker Image (REQ-JENKINS-08) ─────────────────────
        stage('Build Docker Image') {
            when {
                anyOf {
                    branch 'develop'
                    branch 'staging'
                    branch 'main'
                }
            }
            steps {
                sh "docker build -t ${params.IMAGE_NAME}:${env.APP_VERSION} ."
            }
        }

        // ── Stage 7: Push to Registry (REQ-JENKINS-09, REQ-JENKINS-11) ───────
        stage('Push to Registry') {
            when {
                anyOf {
                    branch 'develop'
                    branch 'staging'
                    branch 'main'
                }
            }
            steps {
                echo 'Push placeholder — uncomment and adapt for your registry (see TEAM CONFIGURATION)'

                // ── TEAM CONFIGURATION ────────────────────────────────────────
                // Replace DOCKER_REGISTRY_CREDS with your Jenkins credential ID
                // (a "Username with password" credential for your container registry).
                //
                // withCredentials([
                //     usernamePassword(
                //         credentialsId : 'DOCKER_REGISTRY_CREDS',
                //         usernameVariable: 'REG_USER',
                //         passwordVariable: 'REG_PASS'
                //     )
                // ]) {
                //     sh 'echo "$REG_PASS" | docker login "$DOCKER_REGISTRY" -u "$REG_USER" --password-stdin'
                //     sh "docker tag ${params.IMAGE_NAME}:${env.APP_VERSION} ${params.DOCKER_REGISTRY}/${params.IMAGE_NAME}:${env.APP_VERSION}"
                //     sh "docker push ${params.DOCKER_REGISTRY}/${params.IMAGE_NAME}:${env.APP_VERSION}"
                //     // Optionally tag and push :latest on main
                //     // sh "docker tag ${params.IMAGE_NAME}:${env.APP_VERSION} ${params.DOCKER_REGISTRY}/${params.IMAGE_NAME}:latest"
                //     // sh "docker push ${params.DOCKER_REGISTRY}/${params.IMAGE_NAME}:latest"
                // }
                // ─────────────────────────────────────────────────────────────
            }
        }

        // ── Stage 8: Deploy (REQ-JENKINS-09, REQ-JENKINS-10) ─────────────────
        stage('Deploy') {
            when {
                anyOf {
                    branch 'staging'
                    branch 'main'
                }
            }
            steps {
                // Manual approval gate — pipeline pauses here until a user approves or aborts.
                // Aborting the input will mark the build as ABORTED; no deploy commands will run.
                timeout(time: 30, unit: 'MINUTES') {
                    input(
                        message: "Deploy ${env.APP_VERSION} to ${env.BRANCH_NAME}?",
                        ok     : 'Deploy'
                    )
                }

                echo 'Deploy placeholder — uncomment and adapt for your platform (see TEAM CONFIGURATION)'

                // ── TEAM CONFIGURATION ────────────────────────────────────────
                // Choose ONE of the patterns below and uncomment it.
                // All secrets MUST come from Jenkins Credentials Store — never hardcode values.
                //
                // ── Option A: kubectl (Kubernetes) ────────────────────────────
                // withCredentials([
                //     file(credentialsId: 'KUBECONFIG_ID', variable: 'KUBECONFIG')
                // ]) {
                //     sh "kubectl set image deployment/modular-monolith app=${params.DOCKER_REGISTRY}/${params.IMAGE_NAME}:${env.APP_VERSION}"
                //     sh 'kubectl rollout status deployment/modular-monolith'
                // }
                //
                // ── Option B: fly.io ──────────────────────────────────────────
                // withCredentials([
                //     string(credentialsId: 'FLY_API_TOKEN', variable: 'FLY_API_TOKEN')
                // ]) {
                //     sh "fly deploy --image ${params.DOCKER_REGISTRY}/${params.IMAGE_NAME}:${env.APP_VERSION}"
                // }
                //
                // ── Option C: SSH + docker compose ────────────────────────────
                // withCredentials([
                //     sshUserPrivateKey(credentialsId: 'DEPLOY_SSH_KEY', keyFileVariable: 'SSH_KEY')
                // ]) {
                //     sh """
                //         ssh -i \$SSH_KEY -o StrictHostKeyChecking=no deploy@your-server \\
                //           "cd /opt/app && IMAGE=${params.DOCKER_REGISTRY}/${params.IMAGE_NAME}:${env.APP_VERSION} docker compose up -d"
                //     """
                // }
                // ─────────────────────────────────────────────────────────────
            }
        }

        // ── Stage 9: Smoke Test ───────────────────────────────────────────────
        stage('Smoke Test') {
            when {
                // Only run when a deploy URL was provided
                expression { return params.DEPLOY_URL?.trim() != ''  }
            }
            steps {
                sh "BASE_URL=${params.DEPLOY_URL} bash scripts/smoke-test.sh"
            }
        }

    } // end stages

    // ── Post Actions ──────────────────────────────────────────────────────────
    post {
        always {
            // Archive .trx reports produced by dotnet test
            archiveArtifacts(
                artifacts        : '**/TestResults/**/*.trx',
                allowEmptyArchive: true
            )
            // Publish JUnit-compatible XML results in the Jenkins test view
            junit(
                testResults      : '**/TestResults/**/*.xml',
                allowEmptyArchive: true
            )
            // Remove workspace files to keep agent disk usage bounded
            cleanWs()
        }
        failure {
            // TEAM CONFIGURATION — add your team notification here (Slack, Teams, email, etc.)
            echo 'Pipeline failed — notify your team here'
            // Example Slack notification (requires Jenkins Slack plugin + credential):
            // slackSend(channel: '#ci-alerts', color: 'danger',
            //           message: "FAILED: ${env.JOB_NAME} #${env.BUILD_NUMBER} — ${env.BUILD_URL}")
        }
    }

}
