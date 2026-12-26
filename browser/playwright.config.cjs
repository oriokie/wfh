const { defineConfig } = require('@playwright/test');
const external=process.env.WORKFORCE_URL;
module.exports=defineConfig({
  expect:{timeout:15000}, testDir: '.', testMatch:'**/*.spec.cjs', workers:1, timeout:60000, retries:0,
  use:{baseURL:external||'http://127.0.0.1:5218',viewport:{width:1440,height:1000},
    launchOptions:process.env.CHROME_PATH?{executablePath:process.env.CHROME_PATH}:{},
    trace:'retain-on-failure'},
  webServer: external?undefined:{
    command:'dotnet run --no-launch-profile --project ../Workforce --urls http://127.0.0.1:5218',
    url:'http://127.0.0.1:5218/health/live',
    timeout:120000,
    env:{ASPNETCORE_ENVIRONMENT:'Development',Workforce__Demo:'true',
      Workforce__LocalDb:'Data Source='+require('path').join(require('os').tmpdir(),'wfh-'+Date.now()+'.db')}
  }
});
