ID = 'ch27'
AR_NUM, EN_NUM, EN_NUM_TOC = 'الفصل السادس والعشرون', 'CHAPTER TWENTY-SIX', 'Chapter 26'
AR_TITLE, EN_TITLE = 'الحالة الثالثة: الليلة الأولى في الجناح', 'Case three: the first night on the ward'
AR_TOC, EN_TOC = 'الحالة الثالثة: الليلة الأولى في الجناح', 'Case three: the first night on the ward'
AR_RUN, EN_RUN = 'الفصل السادس والعشرون · محطة التمريض', 'Chapter 26 · The nursing station'
AR_PATH = 'الطريق: <b>التنويم ← محطة التمريض</b>، ثم الجناح'
EN_PATH = 'The way: <b>Inpatient › Nursing station</b>, then the ward'
AR = '''
  <p class="open"><span class="w">في</span> محطة التمريض يُختار الجناح من أعلى الشاشة، فتظهر أعداد الجرعات المستحقة والمتأخرة، ومهام التمريض، والمرضى في الجناح، ثم جدول <b>القياسات والمخاطر</b> لكل مريض: مؤشر الإنذار المبكر NEWS2، وآخر القراءات، وموعد القياس التالي، وخطر السقوط (مورس)، وخطر قرح الفراش (برادن)، ثم سجل إعطاء الأدوية، ومهام التمريض، وتسليم المناوبة. وفي هذا الفصل ما جرى للمريض في ليلته الأولى في جناح باطنة الرجال.</p>
  <h3>مطابقة الأدوية عند الدخول</h3>
  <p>تحت اسم المريض في الجدول شارة <b>مطابقة الأدوية مطلوبة</b>، وهي تفتح صفحة <b>مطابقة الأدوية</b>. وفيها تُسجَّل <b>الأدوية المنزلية</b>: الدواء، والجرعة، وطريقة الإعطاء، وكم مرة، وآخر جرعة، والمصدر، ويُضغط <b>إضافة</b> فيسأل النظام قبل الإضافة. فإن لم يكن للمريض دواء في المنزل اختير «المريض لا يتناول أي أدوية في المنزل». وفي ملف المريض سكري من النوع الثاني وارتفاع في ضغط الدم، فسُجّل له ميتفورمين 500 ملغ مرتين يوميًا، وأملوديبين 5 ملغ مرة يوميًا، وآخر جرعة منهما صباح اليوم.</p>
  <figure><img src="img/92-case3-medrec-add.png" alt=""><figcaption><span class="fn">الشكل 69</span>إضافة دواء منزلي: الدواء والجرعة وطريقة الإعطاء وكم مرة وآخر جرعة.</figcaption></figure>
  <p>وأمام كل دواء قرار الطبيب في أثناء الإقامة: يستمر، أو يُعدَّل، أو يُعلَّق مؤقتًا، أو يُوقف، ومعه السبب. وعُلّق الدواءان هنا: الميتفورمين في أثناء الإنتان وارتفاع اللاكتات، ويُضبط السكر بالأنسولين حسب القياس؛ والأملوديبين لهبوط الضغط حتى يستقر. ثم ضُغط <b>توقيع مطابقة الدخول</b> وأُكّد، فصارت المطابقة «موقّعة» باسم من وقّعها ووقته، وصارت الشارة في محطة التمريض «الأدوية مطابَقة». وتبقى مطابقة الخروج مفتوحة إلى يوم الخروج.</p>
  <figure><img src="img/93-case3-medrec-hold.png" alt=""><figcaption><span class="fn">الشكل 70</span>قرار الطبيب في الدواء المنزلي: «يُعلَّق مؤقتًا» مع السبب.</figcaption></figure>
  <figure><img src="img/94-case3-medrec-signed.png" alt=""><figcaption><span class="fn">الشكل 71</span>مطابقة الدخول بعد توقيعها: الدواءان معلَّقان، وتحت كل منهما سببه ومن قرّره.</figcaption></figure>
  <h3>القياسات ومؤشر الإنذار المبكر</h3>
  <p>من زر <b>الإجراءات</b> في صف المريض يُختار <b>تسجيل القياسات</b>: التنفس، والأكسجين (وهل المريض على أكسجين)، والضغط، والنبض، والحرارة، والألم، ومستوى الوعي. ويحسب النظام NEWS2 إذا اكتملت القراءات السبع، والدرجة التي تستدعي استجابة تفتح مهمة عاجلة للجناح. وكانت القراءات بعد السوائل والمضاد: التنفس 22، والأكسجين 95% بلا أكسجين، والضغط 104/66، والنبض 102، والحرارة 38.4، والألم 3، وهو واعٍ.</p>
  <figure><img src="img/95-case3-obs.png" alt=""><figcaption><span class="fn">الشكل 72</span>تسجيل القياسات: القراءات السبع ومستوى الوعي والألم.</figcaption></figure>
  <p>فحسب النظام NEWS2 بست درجات، «متوسط — استجابة عاجلة»، وحدّد القياس التالي بعد ساعة، وفتح مهمة: «أبلغ الطبيب المعالج الآن وكرر القياس كل ساعة». ولما أُبلغ الطبيب عُلّمت المهمة منفَّذة، وسأل النظام قبل ذلك.</p>
  <h3>خطر السقوط وخطر قرح الفراش</h3>
  <p>ومن الزر نفسه <b>خطر السقوط</b> و<b>قرح الفراش</b>. ولكل منهما أسئلة بدرجاتها، ويجمعها النظام في الأسفل. وفي مقياس مورس: لا سقوط سابق، وتشخيص ثانوي (السكري والضغط)، ولا وسيلة مساعدة، وخط وريدي، ومشية ضعيفة مع الحمى وهبوط الضغط، وهو يعرف قدراته؛ فالمجموع 45، وهو خطر عالٍ. وفي مقياس برادن 18، وهو خطر بسيط.</p>
  <figure><img src="img/96-case3-morse.png" alt=""><figcaption><span class="fn">الشكل 73</span>خطر السقوط بمقياس مورس: الإجابات بدرجاتها، والمجموع 45.</figcaption></figure>
  <figure><img src="img/97-case3-station.png" alt=""><figcaption><span class="fn">الشكل 74</span>محطة التمريض بعد ذلك: المريض في السرير 102-A بـ NEWS2 6، والقياس التالي 23:58، ومورس 45 عالٍ، وبرادن 18 بسيط، و«الأدوية مطابَقة».</figcaption></figure>
  <h3>الأمر الدوائي وتنبيه الحساسية</h3>
  <p>وفي <b>سجل إعطاء الأدوية</b> زر <b>أمر دوائي</b> أمام كل مريض. ويُختار الدواء من قائمة الصيدلية، ثم الجرعة، وطريقة الإعطاء، والساعات، وهل هو عند الحاجة، وهل هو مخدِّر، والملاحظة، ثم يُضغط <b>كتابة الأمر</b> ويُؤكَّد. ويفحص النظام الأمر قبل حفظه: الحساسية، والتعارضات، وحدود الجرعة.</p>
  <p>ولتجربة هذا الفحص كُتب أمر بأموكسيسيلين/كلافولانيك، فرفضه النظام: «هذا الأمر يصطدم بتنبيه سلامة»، وأوله بدرجة «شديد» أن المريض مسجَّل لديه حساسية من البنسلين. ولا يُحفظ الأمر إلا إذا ضُغط <b>اطلب رغم ذلك</b> وكُتب السبب، فيُحفظ السبب مع الأمر. ولم يُطلب هنا.</p>
  <figure><img src="img/98-case3-allergy.png" alt=""><figcaption><span class="fn">الشكل 75</span>تنبيه السلامة: حساسية من البنسلين بدرجة «شديد»؛ ولا يُحفظ الأمر إلا مع سبب مكتوب.</figcaption></figure>
  <p>ثم كُتب الأمر الصحيح: سيفترياكسون 1 جم وريديًا مرة يوميًا في الساعة 08، مع ملاحظة أنه بديل عن البنسلين للحساسية. وحُفظ الأمر، ويظهر في سجل إعطاء الأدوية بساعته. أما صرفه من الصيدلية إلى الجناح وإعطاء جرعاته فموضوع الفصل التالي.</p>
  <figure><img src="img/99-case3-order.png" alt=""><figcaption><span class="fn">الشكل 76</span>الأمر الدوائي: سيفترياكسون 1 جم وريديًا في الساعة 08.</figcaption></figure>
  <aside class="values"><h4>القيم المستعملة</h4><dl>
    <dt>الأدوية المنزلية</dt><dd>ميتفورمين 500 ملغ مرتين يوميًا · أملوديبين 5 ملغ مرة يوميًا · كلاهما يُعلَّق</dd>
    <dt>القياسات</dt><dd>التنفس 22 · الأكسجين 95% · الضغط 104/66 · النبض 102 · الحرارة 38.4 · الألم 3 · واعٍ</dd>
    <dt>المؤشرات</dt><dd>NEWS2 6 · مورس 45 · برادن 18</dd>
    <dt>الأمر المرفوض</dt><dd>أموكسيسيلين/كلافولانيك: حساسية من البنسلين</dd>
    <dt>الأمر المحفوظ</dt><dd>سيفترياكسون 1 جم وريديًا · الساعة 08</dd>
  </dl></aside>
'''
EN = '''
  <p class="open"><span class="w">At</span> the nursing station the ward is chosen at the top of the screen. It shows the doses due and overdue, the nursing tasks and the patients on the ward, then the <b>Observations and risk</b> table for each patient: the NEWS2 early warning score, the last readings, when the next set is due, the falls risk (Morse) and the pressure-injury risk (Braden); then the medication administration record, the nursing tasks and the shift handover. This chapter is the patient's first night in the men's medical ward.</p>
  <h3>Reconciling the medicines on admission</h3>
  <p>Under the patient's name in the table is a <b>Reconcile medicines</b> badge, which opens the <b>Medication reconciliation</b> page. There the <b>Home medicines</b> are recorded: the drug, the dose, the route, how often, the last dose and the source; <b>Add</b> is pressed and the system asks before adding. A patient who takes nothing at home is marked "The patient takes no medicines at home". This patient's file records type 2 diabetes and high blood pressure, so metformin 500 mg twice a day and amlodipine 5 mg once a day were recorded, each last taken this morning.</p>
  <figure><img src="img/en/92-case3-medrec-add.png" alt=""><figcaption><span class="fn">Figure 69.</span>Adding a home medicine: the drug, dose, route, how often and the last dose. (The Arabic screen.)</figcaption></figure>
  <p>Each medicine carries the doctor's decision for the stay: continue, change, hold or stop, with a reason. Both were held here: metformin during the sepsis and the raised lactate, with the blood sugar managed by insulin against the readings; amlodipine for the low blood pressure until it settles. <b>Sign the admission reconciliation</b> was then pressed and confirmed. The reconciliation became "Signed", with who signed it and when, and the badge at the nursing station became "Medicines reconciled". The discharge reconciliation stays open until the day of discharge.</p>
  <figure><img src="img/en/93-case3-medrec-hold.png" alt=""><figcaption><span class="fn">Figure 70.</span>The doctor's decision on a home medicine: "Hold", with the reason. (The Arabic screen.)</figcaption></figure>
  <figure><img src="img/en/94-case3-medrec-signed.png" alt=""><figcaption><span class="fn">Figure 71.</span>The admission reconciliation once signed: both medicines held, each with its reason and who decided it.</figcaption></figure>
  <h3>Observations and the early warning score</h3>
  <p>The <b>Actions</b> button on the patient's row offers <b>Record observations</b>: breathing rate, oxygen saturation (and whether on oxygen), blood pressure, pulse, temperature, pain and level of consciousness. The system scores NEWS2 once all seven readings are in, and a score that calls for a response opens an urgent task for the ward. After the fluids and the antibiotic the readings were: breathing 22, oxygen 95% on air, blood pressure 104/66, pulse 102, temperature 38.4, pain 3, alert.</p>
  <figure><img src="img/en/95-case3-obs.png" alt=""><figcaption><span class="fn">Figure 72.</span>Recording observations: the seven readings, the level of consciousness and the pain. (The Arabic screen.)</figcaption></figure>
  <p>The system scored NEWS2 at 6, "Medium — urgent response", set the next set for an hour later, and opened a task: "tell the attending doctor now and repeat the observations hourly". Once the doctor had been told, the task was marked done; the system asked first.</p>
  <h3>Falls risk and pressure-injury risk</h3>
  <p>The same button offers <b>Falls risk</b> and <b>Pressure injury</b>. Each has questions with their points, added up at the foot. On the Morse scale: no previous fall, a secondary diagnosis (diabetes and high blood pressure), no walking aid, an IV line, a weak gait with the fever and low blood pressure, and he knows his limits: 45 in all, a high risk. On the Braden scale, 18: a mild risk.</p>
  <figure><img src="img/en/96-case3-morse.png" alt=""><figcaption><span class="fn">Figure 73.</span>Falls risk on the Morse scale: the answers with their points, 45 in all. (The Arabic screen.)</figcaption></figure>
  <figure><img src="img/en/97-case3-station.png" alt=""><figcaption><span class="fn">Figure 74.</span>The nursing station afterwards: the patient in bed 102-A with NEWS2 6, the next set at 23:58, Morse 45 high, Braden 18 mild, and "Medicines reconciled".</figcaption></figure>
  <h3>The medication order and the allergy alert</h3>
  <p>The <b>Medication administration record</b> has a <b>Medication order</b> button for each patient. The medicine is chosen from the pharmacy's list, then the dose, the route, the hours, whether it is as needed, whether it is a controlled drug, and a note; <b>Write the order</b> is pressed and confirmed. The system checks the order before saving it: allergies, interactions and dose limits.</p>
  <p>To try this check, an order for amoxicillin/clavulanate was written, and the system refused it: "This order meets a safety alert", the first alert, marked severe, being that the patient is recorded as allergic to penicillin. Such an order is saved only if <b>Order anyway</b> is pressed with a written reason, which is kept with the order. It was not ordered.</p>
  <figure><img src="img/en/98-case3-allergy.png" alt=""><figcaption><span class="fn">Figure 75.</span>The safety alert: a severe penicillin allergy; the order is saved only with a written reason. (The Arabic screen.)</figcaption></figure>
  <p>The right order was then written: ceftriaxone 1 g intravenously once a day at 08, with a note that it replaces penicillin because of the allergy. The order was saved and shows in the administration record at its hour. Sending it from the pharmacy to the ward and giving its doses is the subject of the next chapter.</p>
  <figure><img src="img/en/99-case3-order.png" alt=""><figcaption><span class="fn">Figure 76.</span>The medication order: ceftriaxone 1 g intravenously at 08. (The Arabic screen.)</figcaption></figure>
  <aside class="values"><h4>Values used</h4><dl>
    <dt>Home medicines</dt><dd>metformin 500 mg twice a day · amlodipine 5 mg once a day · both held</dd>
    <dt>Observations</dt><dd>breathing 22 · oxygen 95% · BP 104/66 · pulse 102 · temperature 38.4 · pain 3 · alert</dd>
    <dt>Scores</dt><dd>NEWS2 6 · Morse 45 · Braden 18</dd>
    <dt>Refused order</dt><dd>amoxicillin/clavulanate: penicillin allergy</dd>
    <dt>Saved order</dt><dd>ceftriaxone 1 g IV · at 08</dd>
  </dl></aside>
'''
