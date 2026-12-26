# Run the actual workflow scripts with fake Docker and registry commands.
require 'yaml'
require 'tmpdir'
require 'open3'

workflow = YAML.load_file('.github/workflows/docker-publish.yml')
job = workflow.fetch('jobs').fetch('publish')
abort 'unexpected release trigger' unless job['if'] == "github.event_name == 'push' && startsWith(github.ref, 'refs/tags/v')"
steps = job.fetch('steps').select { |step| step.key?('run') }
validate, revision, publish, promote = steps
abort 'unexpected workflow layout' unless steps.size == 4
abort 'missing prerelease guard' unless promote['if'].include?("!contains(env.VERSION, '-')")

Dir.mktmpdir do |dir|
  env = { 'GITHUB_ENV' => "#{dir}/vars", 'GITHUB_REPOSITORY' => 'Example/App',
          'RUNNER_TEMP' => dir, 'GITHUB_SHA' => '1234', 'IMAGE' => 'ghcr.io/example/app' }
  def run_step(env, script, expected = true)
    output, status = Open3.capture2e(env, 'bash', '-eo', 'pipefail', '-c', script)
    abort "Unexpected result #{status}: #{output}" unless status.success? == expected
    output
  end

  %w[v1.0.0 v0.1.12 v10.3.0-rc.1 v2.3.0-alpha-2].each do |tag|
    run_step(env.merge('GITHUB_REF_NAME' => tag), validate['run'])
    abort tag unless File.readlines(env['GITHUB_ENV'], chomp: true).last(2) ==
      ["VERSION=#{tag[1..]}", "IMAGE=#{env['IMAGE']}"]
  end
  %w[1.0.0 v1.0 v01.0.0 v1.1.1-01 v1.2.3+build v1.2.3- v1.2.3-rc..1].each do |tag|
    run_step(env.merge('GITHUB_REF_NAME' => tag), validate['run'], false)
  end

  mock = <<~'BASH'
    docker() {
      case "$1" in
        image) echo sha256:abc ;;
        inspect) echo 1234 ;;
        push) echo "push $2" ;;
      esac
    }
    skopeo() {
      if [[ "$1" == list-tags ]]; then
        echo '{"Tags":["1.9.0","1.10.0","2.0.0-rc.1","latest","sha-1234"]}'
      elif [[ "$MODE" == missing ]]; then
        echo "manifest unknown" >&2; return 1
      elif [[ "$MODE" == denied ]]; then
        echo "unauthorized" >&2; return 1
      else
        printf '{"config":{"digest":"sha256:%s"}}' "$MODE"
      fi
    }
  BASH
  env['VERSION'] = '1.10.0'
  run_step(env, mock + revision['run'])
  run_step(env.merge('GITHUB_SHA' => 'wrong'), mock + revision['run'], false)
  run_step(env.merge('MODE' => 'denied'), mock + publish['run'], false)
  run_step(env.merge('MODE' => 'different'), mock + publish['run'], false)
  abort 'existing version overwritten' unless run_step(env.merge('MODE' => 'abc'), mock + publish['run']).empty?
  pushes = run_step(env.merge('MODE' => 'missing'), mock + publish['run']).lines.map(&:strip)
  abort pushes.inspect unless pushes == ["push #{env['IMAGE']}:1.10.0", "push #{env['IMAGE']}:sha-1234"]
  abort 'no promotion' unless run_step(env, mock + promote['run']).strip == "push #{env['IMAGE']}:latest"
  abort 'downgrade' unless run_step(env.merge('VERSION' => '1.9.0'), mock + promote['run']).empty?
end
puts 'Release policy checks passed'
