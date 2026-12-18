// Deterministic responses to SSH exec requests. No remote command is passed to a shell.
const id = 'a'.repeat(64);
let version = 41;
let data = { 'app.conf':'port=8080\n', 'level':'info' };
const metadata = { name:'web-gateway',resourceVersion:'71',creationTimestamp:'2026-01-04T12:00:00Z' };
const container = { name:'proxy',image:'nginx:alpine',env:[{name:'token',value:'must-stay-private'}] };
module.exports = (accept,reject,{ command }) => {
  const channel = accept();
  channel.on('error',() => {});
  const send = (value,status = 0) => {
    channel.write(typeof value === 'string' ? value : JSON.stringify(value));
    channel.exit(status);
    channel.end();
  };
  if (command === 'id -u') return send('1000\n');
  if (command.startsWith('/usr/bin/sudo -k -S -p ')) {
    const marker = command.split(' ')[4];
    channel.stderr.write(marker.slice(0,8));
    setTimeout(() => channel.stderr.write(marker.slice(8)),10);
    let received = '';
    let authenticated = false;
    channel.on('data',chunk => {
      if (authenticated) return;
      received += chunk;
      if (received.includes('\n')) {
        authenticated = true;
        received = '';
        if (command.endsWith('/usr/bin/id -u')) send('0\n');
        else channel.stderr.write('HOSTDESK_INPUT_READY\n');
      }
    });
    channel.on('end',() => {
      if (command.includes('python3') && authenticated)
        send([{name:'demo.conf',mode:'640',uid:0,gid:0,editable:true}]);
    });
    return;
  }
  if (command.includes('kubectl process alive')) {
    channel.on('data',() => {});
    channel.on('end',() => send(''));
    channel.write('5432\n');
    return;
  }
  if (command.startsWith('psql -X')) {
    channel.on('data',() => {});
    channel.on('end',() => send('QA row'));
    return;
  }
  if (command === '/bin/sh -s --') {
    channel.on('data',() => {});
    channel.on('end',() => send('script-output'));
    return;
  }
  if (command === '/bin/sh -s') {
    let script = '';
    channel.on('data',chunk => script += chunk);
    channel.on('end',() => send(script.includes('sshd -T') ? 'rootLogin\tpass\nfirewall\treview\ntimeSync\tunknown\n' : ''));
    return;
  }
  if (command.startsWith('LC_ALL=C ps ')) return send('1001 web 1.2 4.1 12:30 nginx\n');
  if (command.includes('/proc/meminfo')) return send([
    'load 1 2 3','network 123 456','io 111 222','temp 49','swap 100 1024','cpu 1000 400','mem 16777216 2400000','disk 104857600 101000000 97% /var',
    'disk 52428800 20480000 40% /','user admin pts/0 2026-01-04 12:00 (10.10.0.2)',
    'user deploy pts/1 2026-01-04 13:20 (10.10.0.3)','up 12 days, 6 hours','cpu 1100 465'
  ].join('\n'));
  if (command.startsWith('journalctl ') || command.includes(' logs ')) return send(
    '2026-01-04 12:02:22 INFO ready\n2026-01-04 12:04:02 WARN retry\n2026-01-04 12:05:00 ERROR timeout\n');
  if (command.startsWith('docker context ls')) return send({ Name:'default',Current:true });
  if (command.endsWith(' image ls')) return send('REPOSITORY TAG\nnginx alpine\n');
  if (command.endsWith(' get nodes')) return send('NAME STATUS\nnode-01 Ready\n');
  if (command.includes("docker --context 'default' ps ")) return send(id+'\tweb-01\tnginx:alpine\trunning\tUp 2 days\t80/tcp\n');
  if (command.includes(' stats ')) return send({ ID:id.slice(0,12),CPUPerc:'12%',MemUsage:'64 MiB' });
  if (command === "docker --context 'default' restart "+id) return send(id);
  if (command.startsWith('kubectl config get-contexts')) return send('staging\nproduction\n\nstaging\n');
  if (command.includes("--context='staging' get namespaces")) return send('default\nfrontend\n');
  if (command.includes("--context='staging' --namespace=default ")) {
    if (command.includes(' get pods ')) return send({ items:[{metadata,spec:{ containers:[container],nodeName:'node-01' },
      status:{ phase:'Running',podIP:'10.0.2.11',conditions:[{type:'Ready',status:'True'}] }}] });
    if (command.includes(' get events ')) return send({ items:[{ metadata,type:'Warning',reason:'BackOff',
      involvedObject:{name:metadata.name},message:'Example back-off',count:3 }] });
    if (command.includes(' get deployments ')) return send({items:[{metadata,spec:{replicas:3,template:{spec:{containers:[container]}}},status:{readyReplicas:2}}]});
    if (command.includes(' rollout restart deployments/web-gateway')) return send('restarted');
    if (command.includes(' get configmaps ')) return send('configmap/web-settings\n');
    if (command.includes(' get configmap web-settings ')) return send({metadata:{resourceVersion:String(version)},data});
    if (command.includes(' patch configmap web-settings ')) {
      let payload = '';
      channel.on('data',chunk => payload += chunk);
      channel.on('end',() => {
        const [check,update] = JSON.parse(payload);
        if (check.value !== String(version) || check.path !== '/metadata/resourceVersion' || update.path !== '/data')
          return send('conflict',1);
        version++;
        data = update.value;
        send('configmap/web-settings');
      });
      return;
    }
  }
  send('unknown',127);
};
