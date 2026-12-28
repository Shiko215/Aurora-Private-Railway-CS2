// Read-only diagnostic, intentionally separate from proposal approval.
const routes = {
  ping: '/ping',
  state: '/state',
  stops: '/transit/stops?type=train&limit=50',
  lines: '/transit/lines?type=train&includeStops=true&limit=50'
};

async function snapshot(port = 8642, request = fetch) {
  if (!Number.isInteger(port) || port < 1 || port > 65535)
    throw new Error('Invalid CS2MCP_PORT');
  const result = {};
  for (const [key, path] of Object.entries(routes)) {
    const response = await request('http://127.0.0.1:' + port + path, {
      method: 'GET', redirect: 'error', signal: AbortSignal.timeout(12000)
    });
    if (!response.ok) throw new Error(path + ' HTTP ' + response.status);
    result[key] = await response.json();
  }
  return result;
}

module.exports = { snapshot };
if (require.main === module) {
  snapshot(Number(process.env.CS2MCP_PORT || 8642))
    .then(data => console.log(JSON.stringify(data, null, 2)))
    .catch(error => {
      console.error('Check CS2MCP and load a city. ' + error.message);
      process.exitCode = 1;
    });
}
