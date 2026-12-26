const {test,expect}=require('@playwright/test');
const {unzipSync,strFromU8}=require('fflate');
const fs=require('node:fs');

const iso=d=>d.toISOString().slice(0,10);
function nextTuesday(){
  const now=new Date();
  now.setUTCDate(now.getUTCDate()+8-((now.getUTCDay()+6)%7));
  return iso(now);
}
async function save(page,date,wfh=false){
  await page.goto('/plan?kind='+(wfh?'wfh':'leave')+'&date='+date);
  const save=page.getByRole('button',{name:wfh?'Book WFH':'Save plan',exact:true});
  await expect(save).toBeEnabled();
  await save.click();
  await expect(page.getByRole('link',{name:'View my requests'})).toBeVisible();
}
async function cancel(page){
  await page.goto('/requests');
  await page.getByRole('button',{name:'Cancel request'}).first().click();
  await page.getByRole('button',{name:'Confirm cancellation'}).click();
  await expect(page.getByText('Request cancelled.',{exact:true})).toBeVisible();
}
async function download(page,date,ics,year){
  await page.goto('/calendar?date='+date+'&view=week');
  await page.getByRole('button',{name:'Download',exact:true}).click();
  if(ics)await page.getByRole('button',{name:/Calendar file/}).click();
  if(year)await page.locator('.cal-file select').first().selectOption({label:'Full year'});
  await page.getByRole('button',{name:'Prepare file'}).click();
  const link=page.getByRole('link',{name:ics?'Download calendar':'Download Excel'});
  await expect(link).toBeVisible({timeout:20000});
  const [d]=await Promise.all([page.waitForEvent('download'),link.click()]);
  expect(await d.failure()).toBeNull();
  const bin=fs.readFileSync(await d.path());
  expect(d.suggestedFilename()).toContain((year?date.slice(0,4):date.slice(0,7))+(ics?'.ics':'.xlsx'));
  if(ics){
    const content=bin.toString('utf8');
    expect(content).toContain('BEGIN:VCALENDAR\r\n');
    expect(content).toContain('DTSTART;VALUE=DATE:'+date.replaceAll('-',''));
    expect(content).toContain('SUMMARY:Planned leave');
    expect(content).not.toContain('Example leave');
    expect(content).toContain('END:VCALENDAR\r\n');
  }else{
    const archive=unzipSync(bin);
    const sheets=Object.keys(archive).filter(p=>/^xl\/worksheets\/sheet\d+\.xml$/.test(p));
    expect(sheets.length).toEqual(year?13:2);
    const text=strFromU8(archive['xl/sharedStrings.xml']);
    expect(text).toContain('Away');
    expect(text).toContain('Maya Cole');
    expect(text).not.toContain('Example leave');
    expect(text).not.toContain('Eli Kim');
  }
  const url=await link.getAttribute('href');
  await page.getByRole('button',{name:'Remove file'}).click();
  await expect(page.getByRole('button',{name:'Prepare file'})).toBeVisible();
  expect((await page.request.get(url)).status()).toBe(404);
}
test('plan leave directly, persist across reload and download all four snapshots',async({page})=>{
  test.setTimeout(120000);
  const day=nextTuesday();
  await save(page,day);
  try{
    await page.goto('/requests');
    await expect(page.getByText('Planned',{exact:true}).first()).toBeVisible();
    for(const ics of [false,true])for(const year of [false,true])await download(page,day,ics,year);
  } finally {await cancel(page)}
});
test('reserve WFH, prevent weekly duplicate, then release claim',async({page})=>{
  const date=nextTuesday();
  await save(page,date,true);
  try{
    const d=new Date(date); d.setUTCDate(d.getUTCDate()+1);
    await page.goto('/plan?kind=wfh&date='+iso(d));
    await expect(page.getByRole('button',{name:'Book WFH',exact:true})).toBeDisabled();
  } finally {await cancel(page)}
});
test('calendar views, personal privacy, mobile and inbox',async({page})=>{
  await page.goto('/calendar');
  for(const view of ['Month','Year','List','Week']){
    await page.getByRole('button',{name:view,exact:true}).click();
    await expect(page.getByRole('button',{name:view,exact:true})).toHaveAttribute('aria-pressed','true');
  }
  await page.getByLabel('Calendar scope').selectOption({index:1});
  await expect(page.getByText('Clearing totals',{exact:false}).first()).toBeAttached();
  await expect(page.locator('main')).not.toContainText('Eli Kim');
  await page.setViewportSize({width:390,height:844});
  for(const url of ['/','/calendar','/plan','/requests','/settings','/tasks','/roster','/outlook']){
    await page.goto(url);
    await expect(page.locator('h1').first()).toBeVisible();
    expect(await page.evaluate(()=>document.body.scrollWidth),url).toBeLessThanOrEqual(390);
    await expect(page.locator('#blazor-error-ui')).toBeHidden();
    await expect(page.locator('main')).not.toContainText('Eli Kim');
  }
  await page.goto('/requests?tab=inbox');
  const mark=page.getByRole('button',{name:'Mark all as read'});
  await mark.click();
  await expect(mark).toBeDisabled();
});
